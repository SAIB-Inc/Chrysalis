"""Checks on tracked and unignored files, including a dirty worktree."""

import os
from pathlib import Path
import re
import subprocess
import unittest
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
HEADER_PREFIX = "// Contains code adapted from "
HEADER_SUFFIX = "; changed for Chrysalis. See THIRD-PARTY-NOTICES.md."
# Executables and archives by their first bytes: (kind, offset, magic). A PE file is found by its header.
MAGIC = (
    ("ELF", 0, b"\x7fELF"),
    ("WebAssembly", 0, b"\x00asm"),
    ("zip", 0, b"PK\x03\x04"),
    ("zip", 0, b"PK\x05\x06"),
    ("gzip", 0, b"\x1f\x8b"),
    ("xz", 0, b"\xfd7zXZ\x00"),
    ("bzip2", 0, b"BZh"),
    ("zstd", 0, b"\x28\xb5\x2f\xfd"),
    ("7z", 0, b"7z\xbc\xaf\x27\x1c"),
    ("tar", 257, b"ustar"),
    *(("Mach-O", 0, bytes.fromhex(magic)) for magic in (
        "feedface", "cefaedfe", "feedfacf", "cffaedfe", "cafebabe", "bebafeca", "cafebabf", "bfbafeca")),
)
COST_MODELS = Path("src/Chrysalis.Plutus.Test/TestData/CostModels/plutigo-v0.12.3")
# The archives committed on purpose, by path and kind. One that is gone is not a failure.
ARCHIVES = {
    COST_MODELS / name: "gzip"
    for name in (
        "node_ground_truth_pv11.json.gz", "node_budget_failures_pv11.json.gz", "node_data_limits_pv11.json.gz")
}


def candidate_files(root):
    names = subprocess.check_output(
        ["git", "ls-files", "-z", "--cached", "--others", "--exclude-standard"], cwd=root
    )
    for name in filter(None, names.split(b"\0")):
        rel = Path(os.fsdecode(name))
        path = root / rel
        if not path.is_symlink() and path.is_file():
            yield rel


def binary_kind(path):
    with path.open("rb") as stream:
        prefix = stream.read(512)
        for kind, offset, magic in MAGIC:
            if prefix.startswith(magic, offset):
                return kind
        if prefix.startswith(b"MZ") and len(prefix) >= 0x40:
            offset = int.from_bytes(prefix[0x3C:0x40], "little")
            if offset >= 0x40:
                stream.seek(offset)
                if stream.read(4) == b"PE\0\0":
                    return "PE"
    return None


def binaries(root):
    kinds = ((path, binary_kind(root / path)) for path in candidate_files(root))
    return {path.as_posix(): kind for path, kind in kinds if kind and ARCHIVES.get(path) != kind}


def first_line(path):
    with path.open("rb") as stream:
        return stream.readline().decode("utf-8-sig", errors="replace").rstrip("\r\n")


def manifest_sources(root, files):
    """The .cs files that the provenance manifests under src/ list (first column, relative to the manifest)."""
    for manifest in files:
        if manifest.parts[0] == "src" and manifest.name.endswith("manifest.tsv"):
            for line in (root / manifest).read_text(encoding="utf-8-sig").split("\n"):
                name = line.split("\t", 1)[0].strip()
                if name.endswith(".cs"):
                    yield manifest.parent / name


def ported_file_issues(root):
    """A ported file starts with the header and is named in the notices by its path, a folder above it or its name."""
    files = list(candidate_files(root))
    first_lines = {path: first_line(root / path) for path in files if path.suffix == ".cs"}
    ported = set(manifest_sources(root, files)) | {
        path for path, line in first_lines.items() if line.startswith(HEADER_PREFIX)}
    text = (root / "THIRD-PARTY-NOTICES.md").read_text(encoding="utf-8")
    tokens = {token.rstrip(".") for token in re.findall(r"[\w./-]+", text)}
    names = {token.rsplit("/", 1)[-1] for token in tokens}
    places = {token.strip("/") for token in tokens if "/" in token.strip("/")}
    issues = []
    for path in sorted(ported):
        line = first_lines.get(path)
        if line is None:
            issues.append(f"{path}: listed in a manifest but not a file of the repository")
            continue
        if not (line.startswith(HEADER_PREFIX) and line.endswith(HEADER_SUFFIX)):
            issues.append(f"{path}: the first line is not the ported-file header")
        if path.name not in names and not any(place.as_posix() in places for place in (path, *path.parents)):
            issues.append(f"{path}: not named in THIRD-PARTY-NOTICES.md")
    return issues


class RepositoryFilesTests(unittest.TestCase):
    def test_no_committed_binaries(self):
        found = binaries(ROOT)
        self.assertFalse(found, "\n".join(f"{path}: {kind}" for path, kind in sorted(found.items())))

    def test_ported_files_carry_their_header_and_stand_in_the_notices(self):
        issues = ported_file_issues(ROOT)
        self.assertFalse(issues, "\n".join(issues))

    def test_readme_lists_the_packed_packages(self):
        # The projects scripts/pack.sh packs: its glob, those with a PackageId. scripts/install-check.py
        # looks each package up as src/<id>/<id>.csproj.
        pack = (ROOT / "scripts/pack.sh").read_text(encoding="utf-8")
        loop = re.search(r"^for proj in (\S+); do$", pack, re.M)
        self.assertTrue(loop and "grep -q '<PackageId>' \"$proj\" || continue" in pack, "no packing loop in pack.sh")
        packed = []
        for project in sorted(ROOT.glob(loop[1])):
            if "<PackageId>" in project.read_text(encoding="utf-8-sig"):
                package = ET.parse(project).getroot()
                package_id = package.findtext(".//PackageId")
                self.assertEqual(project, ROOT / "src" / f"{package_id}/{package_id}.csproj")
                packed.append((package_id, (package.findtext(".//Description") or "").strip()))
        readme = (ROOT / "README.md").read_text(encoding="utf-8")
        table = readme.split("\n## Packages\n", 1)[1].split("\n## ", 1)[0]
        listed = re.findall(r"^\| \*\*([^*]+)\*\* \| (.+?) \|$", table.replace("`", ""), re.M)
        self.assertEqual(sorted(listed), sorted(packed))
