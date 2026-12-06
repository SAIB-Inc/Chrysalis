"""Tests for scripts/cli-capture-linux.py: pins, fetch, preflight, mark, patch and guard. No network, no cardano-cli."""
import importlib.util
import io
import json
import sys
import tarfile
import urllib.error
import urllib.request
from pathlib import Path
from unittest import mock

import pytest

SCRIPT = Path(__file__).resolve().with_name("cli-capture-linux.py")
ROOT = SCRIPT.parent.parent
CLI = ROOT / "src/Chrysalis.Tx.Test/TestData/cli"
BINARY, BIN = "cardano-cli-x86_64-linux", b"synthetic binary\n"
URL = "https://github.com/IntersectMBO/cardano-cli/releases/download/cardano-cli-11.7.0.0/cardano-cli-11.7.0.0-x86_64-linux.tar.gz"
RECIPE = 'SINCE = "T1"\nCASE_IDS = ["OLD"]\n'
FIRST = '''SINCE = "T1"
CASE_IDS = ["OLD"]

def capture(ctx, selected):
    ctx.input(ctx.write("inputs/in.txt", (ctx.into / "inputs/in.txt").read_bytes()), "cli-input", since=SINCE)
    ctx.input(ctx.write("out.tx", b"made"), "tx", since=SINCE)
    ctx.case("OLD", "Old case", [{"tx": "out.tx"}], since=SINCE)
'''
MODULE = '''SINCE = "T2"
CASE_IDS = ["NEW"]

def capture(ctx, selected):
    ctx.link("inputs/fixture.bin", ctx.into.parents[1] / "src/fixture.bin", "cli-input", source=dict(path="src/fixture.bin"), since=SINCE)
    ctx.input(ctx.write("new.tx", b"new payload"), "tx", since=SINCE)
    ctx.case("NEW", "New case", [{"tx": "new.tx"}], since=SINCE)
'''
IGNORED = MODULE.replace("    ctx.case", '    ctx.input(ctx.write("new.ign", b"ignored"), "tx", since=SINCE)\n    ctx.case')


def archive(*members):
    buffer = io.BytesIO()
    with tarfile.open(fileobj=buffer, mode="w:gz") as tar:
        for name, data in members:
            info = tarfile.TarInfo(name)
            if data is None:
                info.type, info.linkname = tarfile.SYMTYPE, "elsewhere"
                tar.addfile(info)
            else:
                info.size = len(data)
                tar.addfile(info, io.BytesIO(data))
    return buffer.getvalue()


GOOD = archive((BINARY, BIN))
FETCH = {  # case: (served archive, error that refuses it)
    "good": (GOOD, None), "cache-hit": (GOOD, None), "corrupt-archive": (GOOD, None), "corrupt-binary": (GOOD, None),
    "wrong-archive": (GOOD + b"x", r"wrong sha256: cardano-cli-.*\.tar\.gz"),
    "missing-member": (archive(("other", BIN)), "missing or not a regular file"),
    "symlink-member": (archive((BINARY, None)), "missing or not a regular file"),
    "wrong-member": (archive((BINARY, b"tampered")), "member has the wrong sha256"),
}


@pytest.fixture
def wrapper():
    spec = importlib.util.spec_from_file_location("cli_capture_linux", SCRIPT)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


@pytest.fixture
def capture(monkeypatch):
    """T1's shared module; every global the wrapper changes comes back when the test ends."""
    monkeypatch.syspath_prepend(str(CLI))
    monkeypatch.setattr(sys, "dont_write_bytecode", sys.dont_write_bytecode)
    module = importlib.import_module("capture")
    for name in ("PLATFORM", "ARCHIVE", "BINARY", "BINARY_SHA", "VERSION", "preflight", "main"):
        monkeypatch.setattr(module, name, getattr(module, name))
    monkeypatch.setattr(module.Capture, "case", module.Capture.case)
    return module


def pin(wrapper, capture, monkeypatch, published, binary=BIN):
    monkeypatch.setattr(wrapper, "BINARY_SHA", capture.sha(binary))
    monkeypatch.setitem(capture.ARCHIVES, "x86_64-linux", capture.sha(published))
    wrapper.swap(capture)


def git(wrapper, top, *args):  # wrapper.git isolates the environment; test commits get explicit authors
    return wrapper.git(top, "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", *args)


def repo(wrapper, tmp_path, files, ignore=""):
    """A git repository: TestData/cli holds `files`, src/fixture.bin is a linkable fixture, .gitignore holds `ignore`."""
    top = tmp_path / "repo"
    for name, data in {"src/fixture.bin": b"linked fixture", ".gitignore": ignore.encode(),
                       **{f"TestData/cli/{k}": v for k, v in files.items()}}.items():
        (top / name).parent.mkdir(parents=True, exist_ok=True)
        (top / name).write_bytes(data)
    for args in (("init", "-q"), ("add", "-A"), ("commit", "-q", "-m", "base")):
        git(wrapper, top, *args)
    return top


def appended(capture, platform, module=MODULE):
    """T1's folder at the base: OLD is captured, cases_T2.py is already committed and not yet in the manifest."""
    def row(path, data, role):
        return capture.manifest_row(dict(path=path, role=role, source="synthetic test", licence="MIT",
                                         bytes=len(data), sha256=capture.sha(data), since="T1"))
    text = capture.manifest_text({"tool": {"sourceCommit": capture.SOURCE, "platform": platform}},
                                 [row("cases.py", RECIPE.encode(), "control"), row("old.tx", b"old payload", "tx")],
                                 [capture.manifest_row(dict(id="OLD", since="T1", rows=[{"tx": "old.tx"}]))])
    return {"cases.py": RECIPE.encode(), "old.tx": b"old payload", "cases_T2.py": module.encode(), "manifest.json": text.encode()}


def run(wrapper, capture, monkeypatch, tmp_path, top, *flags):
    """main() on the repository's TestData/cli, with guard, fetch and preflight stubbed (test_capture.py:66) and git env poisoned."""
    monkeypatch.setattr(wrapper, "guard", lambda root: None)
    monkeypatch.setattr(wrapper, "fetch", lambda *args: None)
    monkeypatch.setattr(capture, "preflight", lambda *_: {"sourceCommit": capture.SOURCE})
    monkeypatch.setattr(sys, "argv", sys.argv)
    monkeypatch.setenv("GIT_DIR", str(tmp_path / "nowhere"))
    monkeypatch.setenv("GIT_INDEX_FILE", str(tmp_path / "poison"))
    seen, real = [], capture.main
    monkeypatch.setattr(capture, "main", lambda: (seen.append(sys.argv[1:]), real()))
    wrapper.main(["--tools", str(tmp_path), "--out", str(tmp_path / "out"), "--into", str(top / "TestData/cli"), *flags])
    return seen


def tree(folder):
    return {p.relative_to(folder).as_posix(): p.read_bytes() for p in sorted(folder.rglob("*")) if p.is_file()}


def test_pins(wrapper, capture, tmp_path):
    other = tmp_path / "root" / CLI.relative_to(ROOT)
    other.mkdir(parents=True)
    (other / "capture.py").write_bytes(Path(capture.__file__).read_bytes() + b"# tampered\n")
    with pytest.raises(ValueError, match=r"capture\.py"):
        wrapper.load_capture(tmp_path / "root")
    assert capture.PLATFORM == "aarch64-darwin"  # refused before any swap
    assert wrapper.load_capture(ROOT) is capture
    assert capture.sha(Path(capture.__file__).read_bytes()) == "d212f0cea87e22b46553d44309109ac2435b8b692b961d30b64b14de882befe5"
    wrapper.swap(capture)
    assert (capture.PLATFORM, capture.ARCHIVE, capture.BINARY) == (
        "x86_64-linux", "cardano-cli-11.7.0.0-x86_64-linux.tar.gz", "cardano-cli-x86_64-linux")
    assert capture.ARCHIVES[capture.PLATFORM] == "08c8dc4efec91bbd0802906d6e8da7ce90394c1dc6f303bc2889702a3825f12b"
    assert capture.BINARY_SHA == "a96f36341459f00a665c45036ac2c47c5607da687392ffe8e5f7bed145876ee3"
    assert capture.VERSION == "cardano-cli 11.7.0.0 - linux-x86_64 - ghc-9.6\ngit rev " + "0" * 40
    assert capture.SOURCE == "24c05829e854f9b2f56dcb9422bff5ff3ff60f77"
    assert [n for n, v in vars(capture).items() if not n.startswith("__") and n != "ARCHIVES"
            and isinstance(v, (str, dict)) and "darwin" in repr(v)] == []


@pytest.mark.parametrize("case", [*FETCH, "http-redirect", "download-error"])
def test_fetch(case, wrapper, capture, monkeypatch, tmp_path, capsys):
    served, error = FETCH.get(case, (GOOD, None))
    pin(wrapper, capture, monkeypatch, GOOD if case == "wrong-archive" else served)
    tools, calls = tmp_path / "tools", []
    if case == "http-redirect":
        handler, request = wrapper.HttpsOnly(), urllib.request.Request(URL)
        with pytest.raises(ValueError) as refused:
            handler.redirect_request(request, None, 302, "Found", {}, "http://example.invalid/a?X-Sig=secret")
        assert "secret" not in str(refused.value)
        assert handler.redirect_request(request, None, 302, "Found", {}, "https://example.invalid/a?X-Sig=secret").full_url.startswith("https://")
        return
    if case == "download-error":  # download() itself: HttpsOnly is installed, and the error carries the code but never the signed URL
        opener = mock.Mock(**{"open.side_effect": urllib.error.HTTPError(URL + "?X-Sig=secret", 403, "Forbidden", {}, None)})
        monkeypatch.setattr(wrapper.urllib.request, "build_opener", build := mock.Mock(return_value=opener))
        with pytest.raises(ValueError, match="403") as refused:
            wrapper.download(URL, io.BytesIO())
        assert wrapper.HttpsOnly in build.call_args.args and "secret" not in str(refused.value)
        return
    if case in ("cache-hit", "corrupt-archive", "corrupt-binary"):
        tools.mkdir()
        (tools / capture.ARCHIVE).write_bytes(b"corrupt" if case == "corrupt-archive" else served)
        if case != "corrupt-archive":
            (tools / capture.BINARY).write_bytes(b"corrupt" if case == "corrupt-binary" else BIN)

    def download(url, out):
        calls.append(url)
        out.write(served)

    if error:
        with pytest.raises(ValueError, match=error):
            wrapper.fetch(capture, tools, download)
        assert not (tools / capture.BINARY).exists()
        assert (tools / capture.ARCHIVE).exists() == (case != "wrong-archive")
        assert {p.name for p in tools.iterdir()} <= {capture.ARCHIVE}  # no temp file is left
        return
    wrapper.fetch(capture, tools, download)
    assert sorted(p.name for p in tools.iterdir()) == sorted([capture.ARCHIVE, capture.BINARY])
    assert ((tools / capture.ARCHIVE).read_bytes(), (tools / capture.BINARY).read_bytes()) == (served, BIN)
    assert tools.stat().st_mode & 0o777 == 0o700 or case != "good"
    assert calls == ([] if case in ("cache-hit", "corrupt-binary") else [URL])
    assert f"cardano-cli cache: {'hit' if case == 'cache-hit' else 'fetched'}" in capsys.readouterr().out


def test_preflight(wrapper, capture, monkeypatch, tmp_path, capsys):
    markers = " ".join(f"{name}-{version}" for name, version in capture.LIBRARIES.items())
    fake = f"#!/bin/sh\ncat <<'EOF'\n{wrapper.VERSION}\nEOF\n# {markers}\n".encode()
    published = archive((BINARY, fake))
    pin(wrapper, capture, monkeypatch, published, fake)
    wrapper.fetch(capture, tmp_path / "tools", lambda url, out: out.write(published))
    wrapper.hook(capture, False)
    tool = capture.preflight(tmp_path / "tools", tmp_path / "cardano-cli", {"HOME": str(tmp_path), "PATH": "/usr/bin:/bin", "LC_ALL": "C"})
    assert (tool["platform"], tool["versionOutput"], tool["binarySha256"], tool["archiveSha256"]) == (
        "x86_64-linux", wrapper.VERSION, capture.sha(fake), capture.sha(published))
    lines = [line for line in capsys.readouterr().out.splitlines() if line.startswith("cardano-cli tool: ")]
    assert [json.loads(line.removeprefix("cardano-cli tool: ")) for line in lines] == [{**tool, "wrapperSha256": capture.sha(SCRIPT.read_bytes())}]


@pytest.mark.parametrize("platform, marked", [("aarch64-darwin", True), ("x86_64-linux", False)])
def test_mark(platform, marked, wrapper, capture, monkeypatch, tmp_path, capsys):
    top = repo(wrapper, tmp_path, appended(capture, platform))
    manifest = top / "TestData/cli/manifest.json"
    before = manifest.read_text()
    run(wrapper, capture, monkeypatch, tmp_path, top, "--only", "NEW")
    after = manifest.read_text()
    cases = {case["id"]: case for case in json.loads(after)["cases"]}
    assert cases["NEW"].get("cli") == (f"x86_64-linux {wrapper.BINARY_SHA}" if marked else None)
    assert "cli" not in cases["OLD"]
    assert all(line in after.splitlines() for line in before.splitlines() if line.startswith("    {"))  # T1's lines stay byte-identical
    assert "cardano-cli tool: " in capsys.readouterr().out


@pytest.mark.parametrize("mode", ["append", "first-run", "ignored", "first-run-stale"])
def test_patch(mode, wrapper, capture, monkeypatch, tmp_path):
    first = mode.startswith("first-run")
    files = {"cases.py": FIRST.encode(), "inputs/in.txt": b"recorded input", **({"out.tx": b"stale"} if mode == "first-run-stale" else {})} if first else appended(
        capture, "aarch64-darwin", IGNORED if mode == "ignored" else MODULE)
    top = repo(wrapper, tmp_path, files, "*.ign\n" if mode == "ignored" else "")
    into, patch, index = top / "TestData/cli", tmp_path / "capture.patch", (top / ".git/index").read_bytes()
    flags = ["--patch", str(patch), *([] if first else ["--only", "NEW"])]
    if mode in ("ignored", "first-run-stale"):
        with pytest.raises(ValueError, match="patch paths" if mode == "ignored" else "differing existing file"):
            run(wrapper, capture, monkeypatch, tmp_path, top, *flags)
        assert not patch.exists()
        return
    seen = run(wrapper, capture, monkeypatch, tmp_path, top, *flags)
    assert seen == [["--tools", str(tmp_path), "--out", str(tmp_path / "out"), "--into", str(into), *([] if first else ["--only", "NEW"])]]
    names = {line.split(" b/", 1)[1] for line in patch.read_text().splitlines() if line.startswith("diff --git ")}
    assert names == {f"TestData/cli/{name}" for name in ("manifest.json", "out.tx" if first else "new.tx")}
    git(wrapper, tmp_path, "clone", "-q", str(top), "clone")
    git(wrapper, tmp_path / "clone", "apply", str(patch))
    assert tree(tmp_path / "clone/TestData/cli") == tree(into)
    assert (top / ".git/index").read_bytes() == index


def test_guard(wrapper, monkeypatch, tmp_path, capsys):
    monkeypatch.setenv("HOME", str(tmp_path))
    system, machine = ["Linux"], ["x86_64"]
    monkeypatch.setattr(wrapper.platform, "system", lambda: system[0])
    monkeypatch.setattr(wrapper.platform, "machine", lambda: machine[0])
    wrapper.guard(tmp_path / "work" / "Tree")
    for root, kind, arch in [(tmp_path / "Tree", "Linux", "x86_64"), (tmp_path / "work" / "a" / "b", "Linux", "x86_64"),
                             (tmp_path / "work" / "Tree", "Darwin", "x86_64"), (tmp_path / "work" / "Tree", "Linux", "aarch64")]:
        system[0], machine[0] = kind, arch
        with pytest.raises(ValueError, match="gcp-run"):
            wrapper.guard(root)
    system[0], machine[0] = "Linux", "x86_64"
    monkeypatch.setattr(wrapper, "ROOT", tmp_path / "Tree")
    monkeypatch.setattr(wrapper, "fetch", lambda *args: pytest.fail("fetched before the guard"))
    with pytest.raises(ValueError, match="gcp-run"):
        wrapper.main(["--tools", str(tmp_path / "tools"), "--out", str(tmp_path / "out")])
    with pytest.raises(SystemExit) as stop:  # -h prints the wrapper's own text before anything else runs
        wrapper.main(["-h"])
    assert stop.value.code == 0 and wrapper.__doc__.splitlines()[0] in capsys.readouterr().out
