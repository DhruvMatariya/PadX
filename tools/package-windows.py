"""Produce and verify a fresh, self-contained Windows x64 distribution with Python 3."""
import hashlib
import json
from pathlib import Path
import struct
import subprocess
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[1]
OUTPUT = ROOT / "artifacts" / "PadX-7C-win-x64.zip"


def require(condition, message):
    if not condition:
        raise ValueError(message)


def runtime(folder, name):
    deps = folder / (name + ".deps.json")
    config = folder / (name + ".runtimeconfig.json")
    exe = folder / (name + ".exe")
    with exe.open("rb") as stream:
        require(stream.read(2) == b"MZ", exe)
        stream.seek(60)
        stream.seek(struct.unpack("<I", stream.read(4))[0])
        require(stream.read(6) == b"PE\0\0\x64\x86", f"Expected AMD64 apphost {exe}")
    manifest = json.loads(deps.read_bytes())
    target = manifest["runtimeTarget"]["name"]
    require(target.endswith("/win-x64"), target)
    frameworks = json.loads(config.read_bytes())["runtimeOptions"]["includedFrameworks"]
    require({"Microsoft.NETCore.App", "Microsoft.WindowsDesktop.App"} <=
            {f["name"] for f in frameworks if f["version"].startswith("10.")}, config)
    files = {exe, deps, config}
    for library in manifest["targets"][target].values():
        for kind in ("runtime", "native", "resources"):
            for path, metadata in library.get(kind, {}).items():
                locale = metadata["locale"] if kind == "resources" else ""
                files.add(folder / locale / Path(path).name)
    files.update(folder.glob("*/*.resources.dll"))
    required = [name + ".dll", "PadX.Core.dll", "coreclr.dll", "hostfxr.dll",
                "hostpolicy.dll", "PresentationFramework.dll", "PresentationCore.dll"]
    if name == "PadX.App":
        required.extend(["Microsoft.Windows.SDK.NET.dll", "WinRT.Runtime.dll"])
    for item in required:
        require(folder / item in files, item)
    for file in files:
        require(file.is_file() and file.stat().st_size and not file.is_symlink(), file)
    print(name, target, len(files), "runtime files verified")
    return files


def package(work):
    out = work / "publish"
    subprocess.run(["dotnet", "publish", "src/PadX.App/PadX.App.csproj", "-c", "Release",
                    "-f", "net10.0-windows10.0.19041.0", "-r", "win-x64", "--self-contained",
                    "true", "--disable-build-servers", "-m:1", "-o", str(out)], cwd=ROOT, check=True)
    # Select from each runtime manifest. Ignore debug symbols and the SDK's extra root Reader stub.
    files = runtime(out, "PadX.App") | runtime(out / "reader", "PadX.Reader")
    entries = {file.relative_to(out).as_posix(): file for file in files}
    for path in ("LICENSE", "doc/installation-and-upgrades.md", "doc/configuration-compatibility.md",
                 "doc/windows-7c.md"):
        entries[path] = ROOT / path
    archive = work / OUTPUT.name
    with zipfile.ZipFile(archive, "x", zipfile.ZIP_DEFLATED) as bundle:
        for name, file in sorted(entries.items()):
            bundle.write(file, name)
    extracted = work / "Extracted PadX"
    with zipfile.ZipFile(archive) as bundle:
        require(bundle.testzip() is None and set(bundle.namelist()) == set(entries), "Invalid ZIP")
        bundle.extractall(extracted)
    for name, file in entries.items():
        require((extracted / name).read_bytes() == file.read_bytes(), name)
    archive.replace(OUTPUT)
    print(OUTPUT, len(entries), "files, SHA256", hashlib.sha256(OUTPUT.read_bytes()).hexdigest())


if __name__ == "__main__":
    OUTPUT.parent.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=OUTPUT.parent) as temporary:
        package(Path(temporary).resolve())
