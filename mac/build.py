"""Assemble the Qwen3-ASR service package for Apple silicon.

Runs on any system: the Mac archive is copied member by member, never unpacked
to disk, so file modes survive on Windows too. Nothing here downloads.

  python -I mac/build.py <llama macos-arm64 .tar.gz> <folder with both .gguf files> <output folder>
"""
import hashlib
from pathlib import Path, PurePosixPath
import struct
import sys
import tarfile
import zipfile

HERE = Path(__file__).resolve().parent
NAME = "ACEDive Qwen ASR"
# Published by GitHub and Hugging Face for exactly these files.
SHA256 = {
    "runtime": "6883f442716abeedd0aedb4cf896a27d2ac20d01a5c0b2acd3bfa02104e240c7",
    "Qwen3-ASR-1.7B-Q8_0.gguf": "cd5f5ce9d7c9c03ff47d54d7f2726e63a39e61e3001640c5d08b6e4d3aed1e6d",
    "mmproj-Qwen3-ASR-1.7B-Q8_0.gguf": "24eaf9a96fa94fe36ed0c1de68d44cccdb3f2229ee614e5b1b5bab951bc37883",
}
LOAD_DYLIB, LOAD_WEAK_DYLIB, REEXPORT_DYLIB = 0xC, 0x80000018, 0x8000001F
RPATH, BUILD_VERSION, CODE_SIGNATURE = 0x8000001C, 0x32, 0x1D
ARM64 = 0x0100000C
# On every Mac since 13.3. Anything newer may only be linked weakly.
SYSTEM = {"/usr/lib/libSystem.B.dylib", "/usr/lib/libc++.1.dylib", "/usr/lib/libobjc.A.dylib"}


def sha256(path):
    digest = hashlib.sha256()
    with open(path, "rb") as source:
        while block := source.read(1 << 20):
            digest.update(block)
    return digest.hexdigest()


def check(path, expected):
    if sha256(path) != expected:
        raise SystemExit(f"SHA256 mismatch: {path}")


def macho(data):
    """Required libraries, rpaths and oldest macOS version of a thin arm64 file."""
    magic, cpu, _, _, count = struct.unpack_from("<5I", data)
    if magic != 0xFEEDFACF or cpu != ARM64:
        raise SystemExit("Not a thin arm64 binary")
    libraries, rpaths, oldest, signed, offset = [], [], None, False, 32
    for _ in range(count):
        command, size = struct.unpack_from("<2I", data, offset)
        if command == LOAD_WEAK_DYLIB and b"@rpath" in data[offset:offset + size]:
            raise SystemExit("A bundled library is optional: decide whether to ship it")
        if command in (LOAD_DYLIB, REEXPORT_DYLIB, RPATH):
            start = offset + struct.unpack_from("<I", data, offset + 8)[0]
            text = data[start:offset + size].split(b"\0")[0].decode()
            (rpaths if command == RPATH else libraries).append(text)
        elif command == BUILD_VERSION:
            version = struct.unpack_from("<I", data, offset + 12)[0]
            oldest = (version >> 16, version >> 8 & 255)
        signed |= command == CODE_SIGNATURE
        offset += size
    if not signed:
        raise SystemExit("Unsigned binary: Apple silicon would refuse it")
    return libraries, rpaths, oldest


def runtime(archive):
    """The server and exactly the bundled libraries it loads, as plain files.

    Each library is stored under the name it is loaded by. No symbolic links:
    a detour over a USB stick or a Windows share would break them.
    """
    with tarfile.open(archive) as source:
        members = {PurePosixPath(m.name).name: m for m in source}

        def read(name):
            member = members[name]
            while member.issym():
                member = members[member.linkname]
            return source.extractfile(member).read()

        files, wanted = {}, ["llama-server"]
        while wanted:
            name = wanted.pop()
            if name in files:
                continue
            files[name] = read(name)
            libraries, rpaths, oldest = macho(files[name])
            if oldest > (13, 3):
                raise SystemExit(f"{name} needs macOS {oldest}")
            for library in libraries:
                if library.startswith("@rpath/"):
                    if not {"@loader_path", "@executable_path"} & {r.rstrip("/.") for r in rpaths}:
                        raise SystemExit(f"{name} does not look next to itself: {rpaths}")
                    wanted.append(library.removeprefix("@rpath/"))
                elif library not in SYSTEM and not library.startswith("/System/Library/Frameworks/"):
                    raise SystemExit(f"{name} needs something a plain Mac lacks: {library}")
        files["LICENSE"] = read("LICENSE")
        return files


def main(archive, models, output):
    check(archive, SHA256["runtime"])
    weights = [name for name in SHA256 if name.endswith(".gguf")]
    for name in weights:
        check(models / name, SHA256[name])
    target = output / "ACEDive-Qwen3-ASR-1.7B-mac-arm64.zip"
    partial = target.with_suffix(".partial")
    output.mkdir(parents=True, exist_ok=True)

    # Stored, not compressed: weights do not shrink, and the same input then
    # gives the same bytes on every system.
    with zipfile.ZipFile(partial, "w") as package:
        def entry(name, executable=False):
            info = zipfile.ZipInfo(f"{NAME}/{name}", (2026, 12, 24, 0, 0, 0))
            info.create_system = 3
            info.external_attr = (0o100755 if executable else 0o100644) << 16
            return info

        def text(source):
            return (HERE / source).read_text("utf-8").replace("\r\n", "\n").encode()

        package.writestr(entry("启动语音服务.command", True), text("start.command"))
        package.writestr(entry("使用说明.txt"), text("README.txt"))
        for name, data in sorted(runtime(archive).items()):
            package.writestr(entry("runtime/" + name, name != "LICENSE"), data)
            print(f"{len(data):>11,}  {name}")
        for name in weights:
            info = entry("model/" + name)
            info.file_size = (models / name).stat().st_size
            with open(models / name, "rb") as source, package.open(info, "w") as sink:
                while block := source.read(1 << 22):
                    sink.write(block)
            print(f"{info.file_size:>11,}  {name}")
    partial.replace(target)
    print(sha256(target), target.name)


if __name__ == "__main__":
    main(*map(Path, sys.argv[1:]))
