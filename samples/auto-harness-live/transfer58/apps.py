"""Scan fresh ranked projects for installed application entry points."""

import sys, json, re, subprocess, concurrent.futures as cf
from pathlib import Path

folder = Path(__file__).resolve().parent
sys.path.insert(0, str(folder.parent / "transfer57"))
from study import excluded
import corpus

root = folder.parents[2] / "artifacts/transfer58"
prior = root.parent / "transfer56"
corpus.root = root
omit = re.compile(
    r"crypto|cipher|password|credential|hash|jwt|proxy|network|scanner|security|bitcoin|blockchain|malware|exploit|pentest|ssh|scrap|auth|vuln|wallet|ethereum|keyring|signing|token|crawler|merkle",
    re.I,
)


def filter_scope(n):
    return not (excluded.search(n) or omit.search(n))


def fetch(n):
    corpus.clone(n)
    (root / (n.replace("/", "--") + ".ready")).touch()


def fresh():
    seen = {
        p.name.replace("--", "/").lower()
        for p in root.parent.glob("transfer*/repos/*")
        if p.parent.parent != root
    }
    old = " ".join(
        p.read_text(errors="ignore")
        for f in (folder.parents[2] / "docs/auto-harness-history", folder.parent)
        for p in f.rglob("*")
        if p.suffix in (".md", ".json", ".py")
        and folder not in p.parents
        and p.stat().st_size < 5000000
    ).lower()
    names = []
    for line in (prior / "frame.jsonl").read_text().splitlines():
        _, n, status = json.loads(line)
        if (
            status == "budget"
            and filter_scope(n)
            and n.lower() not in seen
            and n.lower() not in old
        ):
            names.append(n)
            seen.add(n.lower())
    return names


if __name__ == "__main__":
    names = fresh()
    print(len(names), flush=True)
    (root / "names.json").write_text(json.dumps(names))
    with cf.ThreadPoolExecutor(8) as pool:
        list(pool.map(fetch, names))
