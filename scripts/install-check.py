"""Check the packed metadata and install the packages into clean SDK consumers."""
from base64 import b64encode
from hashlib import sha512
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
from zipfile import BadZipFile, ZipFile

ROOT = Path(__file__).resolve().parents[1]
SHAPES = ("Generator", "Umbrella", "Leaves", "UmbrellaPlusLeaf")
PROVIDER = "Chrysalis.Tx.Providers."
AOT_COMPATIBLE = {"Chrysalis.Codec", "Chrysalis.Crypto", "Chrysalis.Network", "Chrysalis.Plutus", "Chrysalis.Wallet"}
SHIPPED = {project.stem for project in ROOT.glob("src/*/*.csproj") if "<PackageId>" in project.read_text(encoding="utf-8-sig")}


def check_package(path, problems, archives):
    with ZipFile(path) as package:
        entries = set(package.namelist())
        nuspec, = (entry for entry in entries if entry.endswith(".nuspec"))
        metadata, = ET.fromstring(package.read(nuspec)).findall("{*}metadata")
        package_id = metadata.findtext("{*}id")
        version = metadata.findtext("{*}version")
        if not package_id or not version:
            raise ValueError("nuspec has no id or version")
        archives[f"{package_id}/{version}"] = b64encode(sha512(path.read_bytes()).digest()).decode("ascii")
        if (metadata.findtext("{*}description") or "").strip() in ("", "Package Description"):
            problems.append(f"{package_id}: missing or default description")
        repository = metadata.find("{*}repository")
        if repository is None or not repository.get("url", "").strip():
            problems.append(f"{package_id}: missing repository URL")
        if not (metadata.findtext("{*}tags") or "").strip():
            problems.append(f"{package_id}: missing tags")
        if metadata.findtext("{*}readme") != "README.md" or "README.md" not in entries:
            problems.append(f"{package_id}: missing README.md in nuspec or archive")
        license_node = metadata.find("{*}license")
        if (license_node is None or license_node.get("type") != "file"
                or license_node.text != "LICENSE.md" or "LICENSE.md" not in entries):
            problems.append(f"{package_id}: missing file licence LICENSE.md in nuspec or archive")
        if "THIRD-PARTY-NOTICES.md" not in entries:
            problems.append(f"{package_id}: missing THIRD-PARTY-NOTICES.md")
        dlls = {entry for entry in entries if entry.startswith("lib/") and entry.endswith(".dll")}
        for entry in sorted(dlls):
            library = package.read(entry)
            if b"MPDB" not in library:
                problems.append(f"{package_id}: missing MPDB in {entry}")
            marked = b"IsAotCompatible" in library
            if marked != (package_id in AOT_COMPATIBLE):
                problems.append(f"{package_id}: {entry} is {'marked' if marked else 'not marked'} AOT-compatible")
            project_file = ROOT / "src" / package_id / f"{package_id}.csproj"
            for friend in re.findall(r'<InternalsVisibleTo Include="([^"]+)"', project_file.read_text(encoding="utf-8-sig")):
                if friend not in SHIPPED and friend.encode() in library:
                    problems.append(f"{package_id}: {entry} names the friend {friend}, which is not a package")
        if package_id == "Chrysalis" and dlls != {"lib/net11.0/Chrysalis.dll"}:
            problems.append(f"{package_id}: unexpected lib DLLs: {sorted(dlls)}")
        for entry in sorted(entry for entry in entries if re.match(r"build(?:Transitive)?/(?!net11\.0/)", entry)):
            problems.append(f"{package_id}: {entry} is outside the net11.0 folder, so NuGet takes the package for every framework:"
                            " a project on an older framework restores it with no NU1202 and then fails to build")
    project = ROOT / "src" / package_id
    if project.name != package_id or not (project / f"{package_id}.csproj").is_file():
        raise ValueError(f"{package_id}: no corresponding source project")
    for folder, dirs, names in os.walk(project):
        dirs[:] = sorted(set(dirs) - {"bin", "obj"})
        texts = sorted(name for name in names if name.startswith(("LICENSE", "NOTICE")))
        for name in sorted(names):
            match = re.fullmatch(r"(?:(.+)-)?manifest\.tsv", name)
            if match:
                suffix = f"-{match[1]}" if match[1] else ""
                if not any(text.startswith((f"LICENSE{suffix}", f"NOTICE{suffix}")) for text in texts):
                    problems.append(f"{(Path(folder) / name).relative_to(ROOT)}: no required licence text")
        for name in texts:
            entry = f"licenses/{(Path(folder) / name).relative_to(project).as_posix()}"
            if entry not in entries:
                problems.append(f"{package_id}: missing {entry}")


def check_graph(consumer, version, archives, problems):
    name = consumer.name
    assets = json.loads((consumer / "obj/project.assets.json").read_text(encoding="utf-8-sig"))
    ids = set()
    for key, library in assets["libraries"].items():
        package_id, resolved = key.split("/")
        ids.add(package_id)
        if library["type"] != "package" or (package_id.startswith("Chrysalis") and (resolved != version or library.get("sha512", "") != archives.get(key))):
            problems.append(f"{name}: unexpected restored library {key} ({library['type']}); Chrysalis packages must match a local archive at {version}")
    chrysalis = {package_id for package_id in ids if package_id.startswith("Chrysalis")}
    print(f"RESTORED GRAPH {name} {', '.join(sorted(chrysalis))}", flush=True)
    if "Chrysalis.Codec.CodeGen" in ids:
        problems.append(f"{name}: unexpected dependency Chrysalis.Codec.CodeGen; the generator ships inside Chrysalis.Codec")
    if name == "Generator" and chrysalis != {"Chrysalis.Codec"}:
        problems.append(f"{name}: unexpected Chrysalis packages {sorted(chrysalis)}")
    if name == "Umbrella":
        project = ET.parse(ROOT / "src/Chrysalis/Chrysalis.csproj")
        expected = {Path(ref.attrib["Include"].replace("\\", "/")).stem
                    for ref in project.iter("ProjectReference")
                    if ref.get("ReferenceOutputAssembly") != "false" or ref.get("PrivateAssets") == "none"}
        if (chrysalis - {"Chrysalis"}) != expected:
            problems.append(f"{name}: expected dependencies {sorted(expected)}, got {sorted(chrysalis - {'Chrysalis'})}")
        for ref in project.iter("PackageReference"):
            if ref.attrib["Include"] not in ids:
                problems.append(f"{name}: missing dependency {ref.attrib['Include']}")
    if name == "Leaves":
        project = ET.parse(consumer / f"{name}.csproj")
        expected = {ref.attrib["Include"] for ref in project.iter("PackageReference")
                    if ref.attrib["Include"].startswith(PROVIDER)}
        for unwanted in sorted(ids & {"Chrysalis.Network", "Microsoft.Extensions.Configuration.Binder"}):
            problems.append(f"{name}: unexpected dependency {unwanted}")
        if {package_id for package_id in chrysalis if package_id.startswith(PROVIDER)} != expected:
            problems.append(f"{name}: expected only providers {sorted(expected)}")


def check_consumers(feed, version, archives, problems):
    with tempfile.TemporaryDirectory(prefix="chrysalis-install-") as temp:
        root = Path(temp)
        shutil.copytree(ROOT / "test/install-check", root, dirs_exist_ok=True, ignore=shutil.ignore_patterns("bin", "obj"))
        shutil.copy2(ROOT / "global.json", root)
        options = ("--packages", str(root / "packages"), "--source", str(feed),
                   "--source", "https://api.nuget.org/v3/index.json")
        for name in SHAPES:
            consumer = root / name
            for step, args in (("restore", options), ("build", ("--no-restore",)), ("run", ("--no-build",))):
                result = subprocess.run(["dotnet", step, *args, f"-p:ChrysalisVersion={version}"], cwd=consumer)
                print(f"CONSUMER {name} {step} rc={result.returncode}", flush=True)
                if result.returncode:
                    problems.append(f"{name}: {step} failed (exit {result.returncode})")
                    break
            if (consumer / "obj/project.assets.json").is_file():
                check_graph(consumer, version, archives, problems)


def main(feed):
    packages = sorted(feed.glob("*.nupkg"))
    problems, archives = [], {}
    for package in packages:
        try:
            check_package(package, problems, archives)
        except (BadZipFile, ET.ParseError, OSError, ValueError) as exc:
            problems.append(f"{package.name}: {exc}")
    versions = {key.rsplit("/", 1)[1] for key in archives}
    if len(versions) == 1:
        check_consumers(feed, versions.pop(), archives, problems)
    else:
        problems.append(f"expected one package version, got {sorted(versions)}")
    if problems:
        print(*problems, sep="\n")
        print(f"INSTALL CHECK FAILED {len(problems)} problems")
        return 1
    print(f"INSTALL CHECK OK {len(packages)} packages, {len(SHAPES)} consumers")
    return 0


if __name__ == "__main__":
    sys.exit(main(Path(sys.argv[1]).resolve()))
