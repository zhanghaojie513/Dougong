"""Only the curator reads later tests. No post-parent implementation is loaded."""

from pathlib import Path
import sys, time, re

folder = Path(__file__).resolve().parent
sys.path.insert(0, str(folder.parent / "evidence53"))
import mine

mine.root = mine.harness.root = folder.parents[2] / "artifacts/transfer56"
from mine import *
from discover import rank

excluded = re.compile(
    "ghsa|advisory|secur|truststore|crypt|pyhanko|signing|password|auth|vulner|malicious|backtrack|overflow|crash|hang|denial|attack|bypass|redirect|traversal|unsafe|cookie|credential|ssl|certifi|shell|inject|deserializ|exploit|spoof|xxe|xss|cve|access control|sanitiz|remote code|redos|arbitrary|untrusted|payload|command execution|\bdos\b",
    re.I,
)


def stable(t, change=None, blind=False):
    a = run(t, change, blind)
    b = run(t, change, blind)
    check(a["tests"] == b["tests"] and a["calls"] == b["calls"], "unstable")
    return a


def assess(t):
    # The solver receives only the title, parent and parent-localized function.
    public = {k: v for k, v in t.items() if k not in ("tests", "fix")}
    s = src(public)
    check(len(s) <= 4500 and not excluded.search(s), "scope")
    match = discover(public, limit=3)
    check(match is not None, "no stable old coverage")
    public["suite"] = [match["path"]]
    a = stable(public)
    check("failed" not in a["tests"].values(), "old suite red")
    files = set(git(t, "ls-tree", "-r", "--name-only", t["base"]).decode().splitlines())
    existing = [p for p in t["tests"] if p in files]
    before = stable(dict(public, suite=existing))["tests"] if existing else {}
    overlay = stable(t, blind=True)
    new = {
        k
        for k, v in overlay["tests"].items()
        if v == "failed" and before.get(k) != "failed"
    }
    check(new and new.intersection(overlay["calls"]), "no witnessed regression")
    return [
        public,
        dict(base=t["base"], fix=t["fix"], tests=t["tests"], targets=sorted(new)),
    ]


def inspect(n):
    path = root / "repos" / n.replace("/", "--")
    f = root / (path.name + ".checked")
    if f.exists():
        return
    log = []

    def save(reason, pair=None):
        pin(f, dict(repo=n, reason=reason, log=log, pair=pair), True)

    if excluded.search(n):
        return save("out of scope")
    if not (path / ".git/HEAD").exists():
        return save("no checkout")
    try:
        head = git(dict(repo=n), "rev-parse", "HEAD").decode().strip()
        size = git(dict(repo=n), "ls-tree", "-rl", head)
        check(
            len(size) < 800000
            and sum(
                int(x.split()[3]) for x in size.splitlines() if x.split()[3].isdigit()
            )
            < 40000000,
            "size budget",
        )
        log.append(head)
        mine(path)
        for t in read(root / (path.name + ".pool")):
            try:
                check(not excluded.search(str(t)), "scope")
                pair = assess(t)
                print("eligible", n, flush=True)
                return save("eligible", pair)
            except (
                ValueError,
                KeyError,
                subprocess.SubprocessError,
                SyntaxError,
                StopIteration,
                OSError,
            ) as e:
                log.append(
                    [
                        t["base"],
                        (
                            str(e)[:45]
                            if isinstance(e, ValueError) and len(str(e)) < 46
                            else type(e).__name__
                        ),
                    ]
                )
        return save("none")
    except (ValueError, subprocess.SubprocessError, OSError) as e:
        return save(type(e).__name__)


if __name__ == "__main__":
    with cf.ThreadPoolExecutor(5) as pool:
        list(pool.map(inspect, read(root / "origins.json")))
