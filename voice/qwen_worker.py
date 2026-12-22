"""One offline Qwen3-ASR worker per ACEDive listening session."""
import json
import os
import struct
import sys

# Keep Python and native library banners off the response stream.
output = os.fdopen(os.dup(sys.stdout.fileno()), "wb", buffering=0)
os.dup2(sys.stderr.fileno(), sys.stdout.fileno())
os.environ.update(HF_HUB_OFFLINE="1", TRANSFORMERS_OFFLINE="1", HF_HUB_DISABLE_TELEMETRY="1",
                  HF_HUB_DISABLE_PROGRESS_BARS="1", TRANSFORMERS_VERBOSITY="error")


def emit(value):
    output.write(json.dumps(value, ensure_ascii=True).encode("ascii") + b"\n")


def serve():
    import numpy as np
    import torch
    from qwen_asr import Qwen3ASRModel

    if not torch.cuda.is_available():
        emit({"error": "CUDA"})
        return
    languages = {0: None, 1: "Chinese", 2: "English"}
    torch.set_num_threads(4)
    model = Qwen3ASRModel.from_pretrained(
        sys.argv[1], dtype=torch.bfloat16, device_map="cuda:0", local_files_only=True,
        attn_implementation="sdpa", max_inference_batch_size=1, max_new_tokens=512,
    )
    emit({"ready": True})
    source = sys.stdin.buffer
    while True:
        header = source.read(5)
        if not header:
            return
        length, code = struct.unpack("<IB", header)
        language = languages[code]
        if length == 0 or length > 60 * 16000 * 2 or length % 2:
            raise ValueError("bad audio frame size")
        pcm = source.read(length)
        if len(pcm) != length:
            return
        audio = np.frombuffer(pcm, dtype="<i2").astype(np.float32) / 32768.0
        with torch.inference_mode():
            result = model.transcribe(audio=(audio, 16000), language=language)
        emit({"text": result[0].text if result else ""})
        del pcm, audio, result


if __name__ == "__main__":
    try:
        serve()
    except (BrokenPipeError, EOFError):
        pass
    except Exception:
        emit({"error": "QWEN"})
        sys.exit(1)
