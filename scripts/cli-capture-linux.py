#!/usr/bin/env python3
"""Run T1's offline cardano-cli capture (capture.py) on x86_64 Linux with the pinned 11.7.0.0 binary.

capture.py stays T1's file: this script checks its sha256, swaps the platform pins at run time, fetches
the Linux archive into --tools (the cache; HTTPS only, sha256 checked) and runs capture.main() with the
same arguments (--tools --out [--into] [--only IDS]) plus an optional --patch FILE. Like capture.py it runs
only T1's frozen offline allowlist (capture.py:92-99): stake-pool id, genesis key-hash and node
key-hash-VRF are not covered.

One gcp-run call (the box tree is ~/work/<tree>):
  work/bin/gcp-run work/<tree> --fetch benchmarks/out/cli-capture -- bash -c 'set -euo pipefail
  o=benchmarks/out/cli-capture; rm -rf -- "$o"; mkdir -p -- "$o"
  v=$(mktemp -d /tmp/clicap-XXXXXX); trap "rm -rf -- \\"$v\\"" EXIT
  uv venv -q --python 3.14.8 "$v/venv"
  "$v/venv/bin/python" -B scripts/cli-capture-linux.py --tools "$HOME/gcp-data/cardano-cli-11.7.0.0-x86_64-linux" \\
    --out "$o/out" [--into src/<Project>/TestData/<dir>] [--only <IDS>] --patch "$o/capture.patch" 2>&1 | tee "$o/capture.log"'
Then on Fly: git -C work/<tree> apply --check <fetched>/capture.patch && git -C work/<tree> apply <fetched>/capture.patch

The first capture in a folder without manifest.json runs without --only: capture writes only --out, as
T1's own first run did, and --patch copies that result into --into. Every later capture uses --only.
--patch FILE is capture's own folder result (new files plus manifest.json) as one git patch against HEAD.
A case added to a manifest whose header names another platform gets "cli": "x86_64-linux <binary sha256>".
"""
import argparse
import hashlib
import json
import os
import platform
import shutil
import subprocess
import sys
import tarfile
import tempfile
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
CLI = Path("src/Chrysalis.Tx.Test/TestData/cli")
CAPTURE_SHA = "d212f0cea87e22b46553d44309109ac2435b8b692b961d30b64b14de882befe5"  # manifest.json:9
PLATFORM = "x86_64-linux"
BINARY_SHA = "a96f36341459f00a665c45036ac2c47c5607da687392ffe8e5f7bed145876ee3"
VERSION = "cardano-cli 11.7.0.0 - linux-x86_64 - ghc-9.6\ngit rev " + "0" * 40


def guard(root):
    if platform.system() != "Linux" or platform.machine() != "x86_64" or root.parent != Path.home().resolve() / "work":
        raise ValueError("run this through gcp-run on the GCP box: x86_64 Linux, tree at ~/work/<tree>")


def load_capture(root):
    cli = root / CLI
    if hashlib.sha256((cli / "capture.py").read_bytes()).hexdigest() != CAPTURE_SHA:
        raise ValueError("capture.py is not T1's pinned file")
    sys.dont_write_bytecode = True
    sys.path.insert(0, str(cli))
    import capture
    return capture


def swap(capture):
    capture.PLATFORM = PLATFORM
    capture.ARCHIVE = f"{capture.TAG}-{PLATFORM}.tar.gz"
    capture.BINARY = f"cardano-cli-{PLATFORM}"
    capture.BINARY_SHA, capture.VERSION = BINARY_SHA, VERSION


class HttpsOnly(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        if urllib.parse.urlsplit(newurl).scheme != "https":
            raise ValueError("refusing a redirect that leaves HTTPS")  # never print it: it carries a signed query
        return super().redirect_request(req, fp, code, msg, headers, newurl)


def download(url, out):
    try:
        with urllib.request.build_opener(HttpsOnly).open(url, timeout=60) as response:
            shutil.copyfileobj(response, out)
    except urllib.error.URLError as error:
        raise ValueError(f"download failed: {type(error).__name__} {getattr(error, 'code', '')}") from None


def stage(capture, dest, fill, digest):
    """Write dest through a unique temp file beside it; only a file that passes its sha256 is renamed into place."""
    with tempfile.NamedTemporaryFile(dir=dest.parent, prefix=".part-", delete=False) as out:
        try:
            fill(out)
            out.flush()
            capture.require(capture.file_sha(Path(out.name)) == digest, f"wrong sha256: {dest.name}")
            os.replace(out.name, dest)
        except BaseException:
            Path(out.name).unlink(missing_ok=True)
            raise


def fetch(capture, tools, download=download):
    tools.mkdir(mode=0o700, parents=True, exist_ok=True)
    archive, binary, wrote = tools / capture.ARCHIVE, tools / capture.BINARY, False
    want = capture.ARCHIVES[capture.PLATFORM]
    if not archive.is_file() or capture.file_sha(archive) != want:
        url = f"{capture.REPO}/releases/download/{capture.TAG}/{capture.ARCHIVE}"
        stage(capture, archive, lambda out: download(url, out), want)
        wrote = True
    with tarfile.open(archive) as tar:
        member = next((m for m in tar if m.name == capture.BINARY), None)
        capture.require(member is not None and member.isreg(), f"archive member is missing or not a regular file: {capture.BINARY}")
        with tar.extractfile(member) as source:
            capture.require(hashlib.file_digest(source, "sha256").hexdigest() == capture.BINARY_SHA, "archive member has the wrong sha256")
        if not binary.is_file() or capture.file_sha(binary) != capture.BINARY_SHA:
            stage(capture, binary, lambda out: shutil.copyfileobj(tar.extractfile(member), out), capture.BINARY_SHA)
            wrote = True
    print("cardano-cli cache: " + ("fetched" if wrote else "hit"), flush=True)


def hook(capture, mark):
    preflight, case = capture.preflight, capture.Capture.case

    def logged(*args):
        tool = preflight(*args)
        print("cardano-cli tool: " + capture.compact({**tool, "wrapperSha256": capture.file_sha(Path(__file__))}), flush=True)
        return tool

    def marked(ctx, *args, **kwargs):
        before = set(ctx.cases)
        case(ctx, *args, **kwargs)
        for id in ctx.cases.keys() - before:
            ctx.cases[id]["cli"] = f"{PLATFORM} {BINARY_SHA}"

    capture.preflight = logged
    if mark:
        capture.Capture.case = marked


def git(repo, *args, index=None, check=True):
    env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
    env.update(GIT_CONFIG_GLOBAL=os.devnull, GIT_CONFIG_NOSYSTEM="1", **({"GIT_INDEX_FILE": index} if index else {}))
    return subprocess.run(["git", "-C", str(repo), *args], env=env, check=check, capture_output=True)


def make_patch(capture, into, out, patch, first):
    rows = [row["path"] for row in json.loads((out / "manifest.json").read_bytes())["files"] if not row.get("linked")]
    if first:  # an out-only first run: capture wrote only --out, so copy its non-linked files and manifest.json in
        for name in ["manifest.json", *rows]:
            source, dest = out / capture.safe(name), into / capture.safe(name)
            if dest.exists():
                capture.require(dest.read_bytes() == source.read_bytes(), f"refusing a differing existing file: {name}")
            else:
                dest.parent.mkdir(parents=True, exist_ok=True)
                dest.write_bytes(source.read_bytes())
    top = Path(git(into, "rev-parse", "--show-toplevel").stdout.decode().strip()).resolve()
    rel = into.relative_to(top)

    def new(name):  # absent from HEAD, or different
        head = git(top, "rev-parse", "-q", "--verify", f"HEAD:{name}", check=False)
        return head.returncode != 0 or head.stdout != git(top, "hash-object", "--", name).stdout

    expected = {(rel / "manifest.json").as_posix(), *(p for p in ((rel / name).as_posix() for name in rows) if new(p))}
    with tempfile.TemporaryDirectory() as scratch:
        index = str(Path(scratch) / "index")
        git(top, "read-tree", "HEAD", index=index)
        git(top, "add", "-A", "--", rel.as_posix(), index=index)
        names = set(git(top, "diff", "--cached", "--name-only", "-z", "HEAD", "--", rel.as_posix(), index=index).stdout.decode().split("\0")) - {""}
        capture.require(names == expected, f"patch paths differ from the manifest's new rows: {sorted(names ^ expected)}")
        patch.write_bytes(git(top, "diff", "--cached", "--binary", "--full-index", "--no-color", "--no-ext-diff", "--no-renames",
                              "--src-prefix=a/", "--dst-prefix=b/", "HEAD", "--", rel.as_posix(), index=index).stdout)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter, allow_abbrev=False)
    parser.add_argument("--tools", type=Path, required=True, help="the cache directory for the archive and the binary")
    parser.add_argument("--out", type=Path, required=True, help="fresh output directory")
    parser.add_argument("--into", type=Path, help="case module and append destination (capture's default)")
    parser.add_argument("--only", nargs="+")
    parser.add_argument("--patch", type=Path, help="write a git patch of capture's folder result here")
    args = parser.parse_args(argv)
    guard(ROOT)
    capture = load_capture(ROOT)
    swap(capture)
    fetch(capture, args.tools)
    into = (args.into or Path(capture.__file__).parent).resolve()
    manifest = into / "manifest.json"
    hook(capture, manifest.is_file() and json.loads(manifest.read_bytes())["tool"].get("platform") != PLATFORM)
    sys.argv = ["capture.py", "--tools", str(args.tools), "--out", str(args.out),
                *(["--into", str(args.into)] if args.into else []), *(["--only", *args.only] if args.only else [])]
    capture.main()
    if args.patch:
        make_patch(capture, into, args.out.resolve(), args.patch, first=not args.only)


if __name__ == "__main__":
    main()
