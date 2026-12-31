from pathlib import Path
import ast, sys, subprocess, os, json, hashlib

home = Path(__file__).resolve().parent
sys.path.insert(0, str(home.parent / "business47"))
from common47 import source, git, encode, digest, pin, read, check, candidate

root = home.parents[2] / "artifacts/transfer50"
run = root / "study"
report = home.parents[2] / "docs/auto-harness-history/study-50"
tasks = read(home / "tasks.json")


def probe(code, args):
    if not code:
        return
    exe = Path(sys.executable).resolve()
    worker = home / "worker.py"
    check(not any(c in str(exe) + str(worker) for c in ('"', "\\")), "path")
    profile = (
        '(version 1)(allow default)(deny network*)(deny file-write*)(deny process-fork)(deny file-read-data (subpath "/Users") (subpath "/Volumes") (subpath "/private/var"))(allow file-read-data (subpath "'
        + str(exe.parent.parent)
        + '") (literal "'
        + str(worker)
        + '"))'
    )
    try:
        result = json.loads(
            subprocess.check_output(
                ["/usr/bin/sandbox-exec", "-p", profile, exe, "-ISB", worker],
                input=encode(dict(code=code, args=args)),
                cwd="/",
                env={"HOME": "/var/empty", "TZ": "UTC"},
                timeout=4,
                stderr=subprocess.DEVNULL,
            )
        )
        if isinstance(result, list) and (args is None or len(args) == len(result)):
            return result
    except (ValueError, subprocess.SubprocessError):
        pass


if __name__ == "__main__":
    for i, (t, b) in enumerate(zip(tasks, read(home / "blind.json"))):
        s = source(t, t["base"])
        out = probe(s, b["inputs"])
        print(i, t["repo"], len(s), len(out or []), str(out)[:70])
