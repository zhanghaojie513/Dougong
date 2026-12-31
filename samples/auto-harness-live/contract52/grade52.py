"""After sealing, overlay test files only; no repaired implementation is read."""

from seal import *


def blind(t, change=None):
    a, b = run(t, change, True), run(t, change, True)
    check(obs(a) == obs(b), "unstable blind suite")
    return a


def grade(t):
    s = t["base"][:12]
    a = read(study / (s + "parent.runs"))[0]
    b = blind(t)
    targets = {
        k
        for k, v in b["tests"].items()
        if v == "failed" and k in b["calls"] and a["tests"].get(k) != "failed"
    }
    # A matched, previously green test now failing on unchanged source is a proxy for changed expectations.
    labels = {
        k: b["tests"][k] == "failed"
        for k in a["calls"].keys() & b["calls"].keys()
        if a["tests"].get(k) == "passed" and b["tests"].get(k) in ("passed", "failed")
    }
    result = dict(repo=t["repo"], targets=sorted(targets), labels=labels, arms={})
    cache = {}
    for arm in [*modes, "adaptive"]:
        row = read(study / (s + arm + ".result"))
        change, _ = solve(t, arm, row["mode"], False)
        check(digest(change) == row["patch"], "patch")
        score = dict(passed=False)
        if change:
            if change not in cache:
                try:
                    c = blind(t, change)
                    lost = {
                        k
                        for k, v in b["tests"].items()
                        if v == "passed" and c["tests"].get(k) != "passed"
                    }
                    missed = {
                        k
                        for k in targets
                        if c["tests"].get(k) != "passed" or k not in c["calls"]
                    }
                    cache[change] = dict(
                        passed=bool(targets)
                        and not lost
                        and not missed
                        and c["tests"].keys() == b["tests"].keys(),
                        missed=len(missed),
                        lost=len(lost),
                    )
                except (ValueError, subprocess.SubprocessError):
                    cache[change] = dict(passed=False, invalid=True)
            score = cache[change]
        result["arms"][arm] = score
    print(
        t["repo"],
        len(targets),
        len(labels),
        sum(labels.values()),
        [v["passed"] for v in result["arms"].values()],
        flush=True,
    )
    return result


if __name__ == "__main__":
    verify()
    from concurrent.futures import ThreadPoolExecutor

    with ThreadPoolExecutor(3) as pool:
        results = list(pool.map(grade, tasks))
    pin(root / ("holdout-blind.json" if holdout else "blind.json"), results, True)
