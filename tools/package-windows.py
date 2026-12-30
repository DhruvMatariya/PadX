"""Produce and verify a fresh, self-contained Windows x64 distribution with Python 3."""
import hashlib
import json
from pathlib import Path
import shutil
import struct
import xml.etree.ElementTree as ET
import subprocess
import tempfile
import zipfile
import zlib

ROOT = Path(__file__).resolve().parents[1]
PROPS = ET.parse(ROOT / "Directory.Build.props")
VERSION = PROPS.findtext("PropertyGroup/Version")
NUMERIC = PROPS.findtext("PropertyGroup/AssemblyVersion")
OUTPUT = ROOT / "artifacts" / VERSION / f"PadX-{VERSION}-win-x64.zip"


def require(condition, message):
    if not condition:
        raise ValueError(message)


def verify_version(binary):
    with binary.open("rb") as stream:
        # Apphost resources precede the single-file bundle.
        pe = stream.read(16 * 1024 * 1024)
    for value in (VERSION, NUMERIC):
        require((value + "\0").encode("utf-16le") in pe, f"Missing {value} in {binary.name}")


def notices(out, entries):
    # Ship the license and notice files belonging to the resolved runtime dependencies.
    assets = json.loads((ROOT / "src/PadX.App/obj/project.assets.json").read_bytes())
    folders = [Path(item) for item in assets["packageFolders"]]
    for deps in (out / "PadX.App.deps.json", out / "reader/PadX.Reader.deps.json"):
        for library in json.loads(deps.read_bytes())["libraries"]:
            name, version = library.removeprefix("runtimepack.").split("/")
            if name.startswith("PadX."):
                require(version == VERSION, library)
                continue
            relative = Path(name.lower()) / version
            package = next((base / relative for base in folders if (base / relative).is_dir()), None)
            require(package, "Missing dependency notices directory " + library)
            for item in package.iterdir():
                if item.is_file() and item.stem.lower().replace("-", "") in ("license", "thirdpartynotices"):
                    entries[f"notices/{name}/{item.name}"] = item
    require(any("CommunityToolkit.Mvvm/License" in key for key in entries), "Missing Toolkit license")


def runtime(folder, name):
    deps = folder / (name + ".deps.json")
    config = folder / (name + ".runtimeconfig.json")
    exe = folder / (name + ".exe")
    with exe.open("rb") as stream:
        require(stream.read(2) == b"MZ", exe)
        stream.seek(60)
        stream.seek(struct.unpack("<I", stream.read(4))[0])
        require(stream.read(6) == b"PE\0\0\x64\x86", f"Expected AMD64 apphost {exe}")
    for binary in (exe, folder / (name + ".dll")):
        verify_version(binary)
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
    notices(out, entries)
    for path in ("LICENSE", "README.md", "doc/setup.md", "doc/configuration-compatibility.md",
                 "doc/known-limitations.md", "doc/privacy.md", "doc/features.md", "doc/release-notes.md"):
        entries[path] = ROOT / path
    require(not any(name.lower().endswith((".pdb", ".jsonl", ".tmp", ".preset", ".padx", ".bak", ".log"))
                    or (name.endswith(".json") and not name.endswith((".deps.json", ".runtimeconfig.json")))
                    for name in entries), "Unexpected private or development file")
    readme = (ROOT / "README.md").read_text(encoding="utf-8")
    entries["README.md"] = work / "README.md"
    entries["README.md"].write_text(readme.split("## Development")[0] +
                                    "## License" + readme.split("## License")[1], encoding="utf-8")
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


def digest(file):
    with file.open("rb") as stream:
        sha = hashlib.sha256()
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            sha.update(chunk)
        return sha.hexdigest()


def publish_tool(work, name, properties):
    folder = work / name
    subprocess.run(["dotnet", "publish", "tools/PadX.Setup/PadX.Setup.csproj", "-c", "Release",
                    "-r", "win-x64", "--self-contained", "true", "-p:PublishSingleFile=true",
                    "-p:IncludeNativeLibrariesForSelfExtract=true", "-p:DebugType=None",
                    "-p:EnableCompressionInSingleFile=true", "--disable-build-servers",
                    "-m:1", "-o", str(folder), *properties], cwd=ROOT, check=True)
    exe = folder / (name + ".exe")
    require(set(folder.iterdir()) == {exe}, list(folder.iterdir()))
    with exe.open("rb") as stream:
        require(stream.read(2) == b"MZ", exe)
        stream.seek(60)
        stream.seek(struct.unpack("<I", stream.read(4))[0])
        require(stream.read(6) == b"PE\0\0\x64\x86", exe)
        stream.seek(24 + 68 - 6, 1)
        require(stream.read(2) == b"\x02\0", "Expected Windows GUI subsystem")
        stream.seek(max(0, exe.stat().st_size - 65536))
        metadata = stream.read()
        for dll in (name + ".dll", "PadX.Core.dll", "System.Private.CoreLib.dll", "System.Windows.Forms.dll"):
            require(dll.encode() in metadata, "Missing bundle entry " + dll)
    verify_version(exe)
    print(name, exe.stat().st_size, digest(exe))
    return exe


def verify_embedded(setup, removal):
    # The .NET 10 bundle directory stores offset, size, deflated size, type and short name.
    with setup.open("rb") as stream:
        stream.seek(-65536, 2)
        index = stream.read().rfind(b"PadX-Setup-x64.dll")
        require(index >= 26, "Missing setup assembly")
        stream.seek(-65536 + index - 26, 2)
        offset, size, compressed = struct.unpack("<QQQ", stream.read(24))
        stream.seek(offset)
        assembly = zlib.decompress(stream.read(compressed), -15) if compressed else stream.read(size)
        require(len(assembly) == size and assembly.startswith(b"MZ"), "Invalid setup assembly")
    for resource in (OUTPUT, removal):
        require(resource.read_bytes() in assembly, "Embedded bytes differ for " + resource.name)
    require(digest(OUTPUT).upper().encode() in assembly, "Missing payload digest")
    print("Embedded ZIP, digest and uninstaller verified")


def installer(work):
    removal = publish_tool(work, "PadX-Uninstall", [])
    setup = publish_tool(work, "PadX-Setup-x64", [
        "-p:Payload=" + str(OUTPUT), "-p:PayloadHash=" + digest(OUTPUT).upper(),
        "-p:RemovalTool=" + str(removal)])
    verify_embedded(setup, removal)
    removal.replace(OUTPUT.parent / removal.name)
    final = OUTPUT.parent / setup.name
    setup.replace(final)
    for guide in ("setup.md", "known-limitations.md", "release-notes.md"):
        shutil.copyfile(ROOT / "doc" / guide, OUTPUT.parent / guide)
    checks = OUTPUT.parent / f"PadX-{VERSION}-SHA256.txt"
    checks.write_text("".join(f"{digest(path)}  {path.name}\n" for path in
                              (final, OUTPUT, OUTPUT.parent / removal.name)), encoding="ascii")
    print(checks.read_text())


if __name__ == "__main__":
    OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=OUTPUT.parent) as temporary:
        work = Path(temporary).resolve()
        package(work)
        installer(work)
