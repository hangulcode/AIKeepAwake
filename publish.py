"""Windows 단일 실행 파일과 macOS 앱 번들을 만든다. Python 표준 라이브러리만 사용한다."""

import argparse
from pathlib import Path
import plistlib
import struct
import subprocess
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parent
OUTPUT = ROOT / "bin" / "Release"
TARGETS = ("win-x64", "osx-arm64", "osx-x64")
BUNDLE = "AI Keep Awake.app/Contents/"


def mac_icon():
    # 기존 ICO에 들어 있는 PNG를 변환 없이 ICNS 컨테이너에 담는다.
    ico = (ROOT / "App" / "awake.ico").read_bytes()
    types = {16: b"icp4", 32: b"icp5", 64: b"icp6", 128: b"ic07", 0: b"ic08"}
    chunks = bytearray()
    for i in range(struct.unpack_from("<H", ico, 4)[0]):
        width, size, offset = struct.unpack_from("<B7xII", ico, 6 + i * 16)
        if width in types:
            data = ico[offset:offset + size]
            if not data.startswith(b"\x89PNG\r\n\x1a\n"):
                raise ValueError("Expected PNG in awake.ico")
            chunks += struct.pack(">4sI", types[width], size + 8) + data
    return struct.pack(">4sI", b"icns", len(chunks) + 8) + chunks


def mac_package(folder, rid, target):
    info = {
        "CFBundleIdentifier": "app.aikeepawake.desktop",
        "CFBundleName": "AI Keep Awake",
        "CFBundleDisplayName": "AI Keep Awake",
        "CFBundleExecutable": "AIKeepAwake",
        "CFBundleIconFile": "awake.icns",
        "CFBundleVersion": "1",
        "CFBundleShortVersionString": "1.0.0",
        "CFBundlePackageType": "APPL",
        "NSHighResolutionCapable": True,
    }
    cpu = {"osx-arm64": 0x0100000C, "osx-x64": 0x01000007}[rid]
    if (folder / "AIKeepAwake").read_bytes()[:8] != struct.pack("<II", 0xFEEDFACF, cpu):
        raise ValueError(f"Wrong app host for {rid}")

    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as archive:
        def add(name, data, executable=False):
            # Windows에서 생성해도 macOS 압축 해제 후 실행 권한이 남아야 한다.
            entry = zipfile.ZipInfo(BUNDLE + name)
            entry.create_system = 3
            entry.external_attr = (0o100755 if executable else 0o100644) << 16
            archive.writestr(entry, data, compress_type=zipfile.ZIP_DEFLATED)

        add("Info.plist", plistlib.dumps(info))
        add("Resources/awake.icns", mac_icon())
        for path in sorted(folder.rglob("*")):
            if path.is_file():
                name = path.relative_to(folder).as_posix()
                add("MacOS/" + name, path.read_bytes(), name in {"AIKeepAwake", "createdump"} or name.endswith(".dylib"))

    with zipfile.ZipFile(target) as archive:
        for name in ("AIKeepAwake", "AIKeepAwake.dll", "libAvaloniaNative.dylib", "libSkiaSharp.dylib",
                     "libHarfBuzzSharp.dylib", "libhostfxr.dylib", "libcoreclr.dylib"):
            entry = archive.getinfo(BUNDLE + "MacOS/" + name)
            if name == "AIKeepAwake" and not (entry.external_attr >> 16) & 0o111:
                raise ValueError("Missing executable permission")
        if archive.testzip():
            raise ValueError("ZIP integrity check failed")


def publish(rid):
    with tempfile.TemporaryDirectory(dir=OUTPUT) as temp:
        folder = Path(temp) / "publish"
        args = ["dotnet", "publish", "App/AIKeepAwake.csproj", "-r", rid, "-c", "Release",
                "--self-contained", "true", "-p:DebugType=None", "-o", str(folder)]
        if rid == "win-x64":
            args += ["-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true"]
        subprocess.run(args, cwd=ROOT, check=True)
        if rid == "win-x64":
            artifact = folder / "AIKeepAwake.exe"
            # 일부 Skia 패키지는 네이티브 디버그 심볼을 별도 파일로 제공한다.
            if [p for p in folder.iterdir() if p.suffix != ".pdb"] != [artifact]:
                raise ValueError("Expected one standalone executable")
        else:
            artifact = Path(temp) / f"AIKeepAwake-{rid}.zip"
            mac_package(folder, rid, artifact)
        artifact.replace(OUTPUT / artifact.name)
        print(OUTPUT / artifact.name, flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("target", choices=TARGETS, nargs="?")
    target = parser.parse_args().target
    OUTPUT.mkdir(parents=True, exist_ok=True)
    for rid in ([target] if target else TARGETS):
        publish(rid)
