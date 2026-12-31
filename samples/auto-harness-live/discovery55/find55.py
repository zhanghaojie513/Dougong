from pathlib import Path
import sys, re, concurrent.futures as cf, collections

here = Path(__file__).resolve().parent
sys.path.insert(0, str(here.parent / "trace51"))
import harness

harness.root = here.parents[2] / "artifacts/transfer55"
harness.home = here
from harness import *


def candidates(repo):
    t = dict(repo=repo)
    log = git(
        t, "log", "-1500", "--no-merges", "--format=@@%H %s", "--name-only"
    ).decode(errors="ignore")
    rows = []
    prev = ""
    for part in log.split("@@")[1:]:
        head, *paths = part.splitlines()
        if not re.match("[a-f0-9]{40} ", head):
            continue
        h, title = head.split(" ", 1)
        py = [x for x in paths if x.endswith(".py")]
        tests = [x for x in py if "test" in x and re.fullmatch(r"[\w./-]+", x)]
        urgent = bool(
            re.search(
                "fail.*test|test.*fail|xfail|regression test|reproduc|demonstrat|expos.*bug|show.*bug|test.*bug",
                title,
                re.I,
            )
        )
        sibling = bool(
            re.search(
                r"\b(fix|correct|handle|support|avoid|allow|implement)", prev, re.I
            )
        )
        prev = title
        if (
            not tests
            or len(py) != len(tests)
            or len(tests) > 3
            or not (urgent or sibling or re.search("test|case|issue|bug", title, re.I))
        ):
            continue
        if re.search(
            "cve|secur|inject|vulner|auth|password|exploit|xss|crypto|dos attack|overflow|traversal|redirect|ssl|ci:|flake|typing|mypy|lint",
            title,
            re.I,
        ):
            continue
        for path in tests:
            rows.append(
                (
                    (not urgent, not sibling),
                    dict(
                        t,
                        base=h,
                        title=title,
                        path="scan.py",
                        name="scan",
                        suite=[path],
                    ),
                )
            )
    return [v for _, v in sorted(rows, key=lambda r: r[0])][:18]


def scan(p):
    if not (p / ".git/HEAD").exists():
        return
    try:
        rows = candidates(p.name.replace("--", "/"))
    except subprocess.CalledProcessError:
        return
    for t in rows:
        key = root / (t["base"] + digest(t["suite"])[:5] + ".scan")
        if key.exists():
            continue
        try:
            r = run(t)
            failed = {
                k: v
                for k, v in r["failures"].items()
                if r["tests"].get(k) == "failed" and r["trace"].get(k)
            }
            ok = sum(v == "passed" for v in r["tests"].values())
            if failed and ok:
                print(
                    p.name,
                    t["base"][:7],
                    len(failed),
                    ok,
                    t["title"][:75],
                    str(next(iter(failed.values())))[:120],
                    flush=True,
                )
                pin(key, [t, r], True)
            else:
                pin(key, [t, None], True)
        except (ValueError, subprocess.SubprocessError, KeyError):
            continue


if __name__ == "__main__":
    with cf.ThreadPoolExecutor(5) as pool:
        list(pool.map(scan, sorted((root / "repos").iterdir())))
