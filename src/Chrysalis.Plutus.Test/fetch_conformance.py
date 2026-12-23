"""Fetch the pinned conformance corpora with git; git's object ids prove the content and the tests check the digests."""
import json, os, shutil, stat, subprocess, sys, tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
CORPORA = HERE / "plutus-conformance"


def git(folder, *args):
    return subprocess.run(["git", *args], cwd=folder, check=True, stdout=subprocess.PIPE, text=True).stdout.strip()


def remove(folder):
    for path in [folder, *folder.rglob("*")]:
        path.chmod(stat.S_IRWXU)  # git keeps its objects read-only, which Windows will not delete
    shutil.rmtree(folder)


def fetch(pin_path):
    pin = json.loads(pin_path.read_text(encoding="utf-8"))
    tree, blobs = pin["tree"], pin["blobs"]
    target = CORPORA / tree["id"]  # a folder named by the tree id appears only when its content is complete
    if target.is_dir():
        print(f"conformance: ok {tree['id']}")
        return
    folders = [f"{tree['path']}/{name}" for name in pin["select"]] if "select" in pin else [tree["path"]]
    CORPORA.mkdir(exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix=".fetch-", dir=CORPORA))
    try:
        git(work, "init", "--quiet")
        git(work, "config", "core.autocrlf", "false")
        git(work, "config", "core.eol", "lf")
        git(work, "config", "core.longpaths", "true")
        git(work, "remote", "add", "origin", pin["source"])
        git(work, "-c", "protocol.version=2", "fetch", "--quiet", "--depth", "1", "--filter=blob:none", "origin", pin["commit"])
        for path, expected in [(tree["path"], tree["id"]), *blobs.items()]:
            if git(work, "rev-parse", f"FETCH_HEAD:{path}") != expected:
                sys.exit(f"conformance: fail verify {tree['id']} {path}")
        git(work, "sparse-checkout", "set", "--no-cone", "--", *(f"/{folder}/" for folder in folders), *(f"/{path}" for path in blobs))
        git(work, "checkout", "--quiet", "--detach", "FETCH_HEAD")
        remove(work / ".git")
        work.chmod(0o755)  # mkdtemp makes it private to its owner
        os.replace(work, target)
    finally:
        if work.exists():
            remove(work)
    print(f"conformance: fetched {tree['id']}")


if __name__ == "__main__":
    pins = sorted(HERE.glob("conformance*.json"))
    if not pins:
        sys.exit("conformance: fail no pin file")
    try:
        for pin in pins:
            fetch(pin)
    except (OSError, subprocess.CalledProcessError) as error:
        sys.exit(f"conformance: fail {error}")
