"""Check the worker ABI without importing the model, CUDA or any third-party package."""
import json
from pathlib import Path
import struct
import subprocess
import sys

# The isolated interpreter cannot import site packages. Only synthetic PCM is used.
fixture = """
import contextlib, runpy, sys
from types import SimpleNamespace as NS
class Audio:
    def astype(self, name): return self
    def __truediv__(self, divisor): return self
def pcm(data, dtype):
    assert data == b'\\x03\\x00\\x04\\x00' and dtype == '<i2'
    return Audio()
def load(path, **options):
    assert path == 'fake-weights' and options['local_files_only']
    def reply(audio, language):
        assert audio[1] == 16000
        return [NS(text=language or 'auto')]
    return NS(transcribe=reply)
sys.modules['torch']=NS(cuda=NS(is_available=lambda:True),bfloat16=0,set_num_threads=lambda n:None,
                        inference_mode=contextlib.nullcontext)
sys.modules['numpy']=NS(frombuffer=pcm,float32=float)
sys.modules['qwen_asr']=NS(Qwen3ASRModel=NS(from_pretrained=load))
sys.argv=sys.argv[1:]
runpy.run_path(sys.argv[0],run_name='__main__')
"""
worker = Path(__file__).resolve().parents[1]/"voice"/"qwen_worker.py"
data = b"".join(struct.pack("<IBhh",4,code,3,4) for code in [1,2,0])
run = subprocess.run([sys.executable,"-I","-S","-c",fixture,str(worker),"fake-weights"],
                     input=data,stdout=subprocess.PIPE,check=True,timeout=10)
messages = [json.loads(line) for line in run.stdout.splitlines()]
assert messages == [{"ready":True},{"text":"Chinese"},{"text":"English"},{"text":"auto"}],messages
print("OK isolated worker protocol")
