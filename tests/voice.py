"""Replay synthetic Chinese speech via Silero and a local transcription engine.
No microphone source, model task, desktop capture or input is used.
"""
from array import array
import base64
import math
import random
from pathlib import Path
import subprocess
import sys
import tempfile
import wave

ROOT = Path(__file__).resolve().parents[1]
EXE = Path(sys.argv[1]).resolve() if len(sys.argv)>1 else ROOT/"voice/bin/Release/net8.0-windows/ACEDive.Speech.exe"
engine = sys.argv[2] if len(sys.argv)>2 else "qwen"
assert engine in ("qwen", "whisper")
synthesis = r"""
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
Add-Type -AssemblyName System.Speech
$synth=[System.Speech.Synthesis.SpeechSynthesizer]::new()
try {
    $synth.SelectVoiceByHints([System.Speech.Synthesis.VoiceGender]::Female,[System.Speech.Synthesis.VoiceAge]::Adult,
        0,[Globalization.CultureInfo]::GetCultureInfo('zh-CN'))
    $format=[System.Speech.AudioFormat.SpeechAudioFormatInfo]::new(16000,
        [System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen,[System.Speech.AudioFormat.AudioChannel]::Mono)
    $i=0
    foreach ($phrase in @('请打开计算器','帮我打开记事本','下一页','打开','打开记事本','打开记事本')) {
        if ($i -eq 5) { $synth.Rate=3 }
        $synth.SetOutputToWaveFile((Join-Path $PWD "$i.wav"),$format)
        $synth.Speak($phrase)
        $synth.SetOutputToNull()
        $i++
    }
} finally { $synth.Dispose() }
"""


def pcm(path):
    with wave.open(str(path), "rb") as sound:
        assert (sound.getnchannels(), sound.getsampwidth(), sound.getframerate()) == (1, 2, 16000)
        data = sound.readframes(sound.getnframes())
    # Trim TTS's extra silence so the test controls the inter-phrase gap.
    active = [i for i, x in enumerate(memoryview(data).cast("h")) if abs(x)>90]
    return data[max(0,active[0]-400)*2:(active[-1]+400)*2]


def at_peak(data, db):
    samples = array("h", data)
    factor = 32767 * 10**(db/20) / max(map(abs, samples))
    return array("h", (round(s * factor) for s in samples)).tobytes()


cases = []


def add_case(folder, name, audio, expected):
    path = folder / (name+".wav")
    with wave.open(str(path), "wb") as sound:
        sound.setparams((1, 2, 16000, 0, "NONE", ""))
        sound.writeframes(audio)
    cases.append((name, path, expected))


def run_batch():
    result = subprocess.run([EXE, "--waves", engine, *(path for _,path,_ in cases)],
                            capture_output=True, encoding="utf-8", timeout=180)
    assert result.returncode==0, result.stdout
    groups = []
    for line in result.stdout.splitlines():
        if line=="READY":
            groups.append([])
        else:
            groups[-1].append(line)
    assert len(groups)==len(cases)
    for (name, _, expected), lines in zip(cases, groups):
        count = len(expected)
        print(name, lines, flush=True)
        assert lines.count("VOICE")==count
        texts = [x[5:] for x in lines if x.startswith("TEXT ")]
        assert len(texts)==count and len(lines)==count*3
        assert sum(s.startswith("TRANSCRIBING ") for s in lines)==count
        for word, text in zip(expected, texts):
            assert text and word in text, (name,word,text)


with tempfile.TemporaryDirectory() as temp:
    folder = Path(temp)
    encoded = base64.b64encode(synthesis.encode("utf-16le")).decode()
    subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded],
                   cwd=folder, check=True, timeout=30)
    a, b = pcm(folder/"0.wav"), pcm(folder/"1.wav")
    silence = bytes(32000)
    add_case(folder, "quiet", silence+b"\xff\x7f"+silence, [])
    add_case(folder, "continuous", silence+a+silence+b+silence, ["计算器", "记事本"])
    add_case(folder, "short-pause", silence+a+bytes(3200)+b+silence, ["计算器"])
    for number, expected in [(2, "下一页"), (3, "打开")]:
        audio = pcm(folder/f"{number}.wav")
        add_case(folder, f"zh-{number}", silence+audio+silence, [expected])
    notepad = pcm(folder/"4.wav")
    for db in (-6, -36, -42, -48, -54, -60):
        add_case(folder, f"notepad{db}", silence+at_peak(notepad, db)+silence, ["打开记事本"])
    fast = at_peak(pcm(folder/"5.wav"), -44)
    impulse = bytearray(silence)
    impulse[-1600:-1598] = b"\xff\x7f"  # 50 ms before the first word
    add_case(folder, "loud-click-before-quiet", bytes(impulse)+fast+silence, ["打开记事本"])
    add_case(folder, "loud-then-quiet", silence+at_peak(notepad, -6)+silence+at_peak(notepad, -54)+silence,
             ["打开记事本","打开记事本"])
    rng = random.Random(882)
    noise = array("h", (round(rng.gauss(0, 30)+240*math.sin(i*math.pi/160)) for i in range(64000)))
    add_case(folder, "hum-noise", noise.tobytes(), [])
    if engine=="qwen":
        # The same relative noise levels as the engine comparison.
        for label,db in [("clean",-100),("ambient",-42),("noisy",-37)]:
            for i,expected in enumerate(["请打开计算器","帮我打开记事本","下一页","打开","打开记事本","打开记事本"]):
                gen = random.Random(882)
                raw = array("h", silence+at_peak(pcm(folder/f"{i}.wav"),-12)+silence)
                mixed = array("h",(round(x+gen.gauss(0,32767*10**(db/20))) for x in raw))
                add_case(folder,f"{label}-{i}",mixed.tobytes(),[expected])
    run_batch()
    print("OK", engine, "+ Silero")
