"""Only after global seal. Overlay revised tests, never revised implementations."""

from trial import *


def grade(pair):
    t, b = pair
    check(t["base"] == b["base"], "base")
    key = t["base"][:12]
    parent = read(out / (key + ".parent"))
    result = dict(
        repo=t["repo"],
        tests=len(parent["tests"]),
        covered=len(parent["calls"]),
        arms={},
    )
    task = dict(t, **b)
    try:
        paths = set(
            git(t, "ls-tree", "-r", "--name-only", t["base"]).decode().splitlines()
        )
        existing = [path for path in b["tests"] if path in paths]
        baseline = observe(dict(t, suite=existing))["tests"] if existing else {}
        old = observe(task, blind=True)
        targets = {
            k
            for k, v in old["tests"].items()
            if v == "failed" and baseline.get(k) != "failed"
        }
        result.update(
            failures=sorted(targets), reached=sorted(targets & old["calls"].keys())
        )
    except (ValueError, subprocess.SubprocessError) as e:
        result.update(error=type(e).__name__)
        targets = set()
    cache = {}
    for arm in ["online", *arms]:
        stem = out / (key + "-" + arm)
        row = read(stem.with_suffix(".row"))
        change = decode(t, row["mode"], read(stem.with_suffix(".response")))
        check(digest(change) == row["patch"], "changed")
        if change not in cache:
            passed = False
            if change and targets:
                try:
                    new = observe(task, change, True)
                    required = targets | {
                        k for k, v in old["tests"].items() if v == "passed"
                    }
                    passed = (
                        bool(result["reached"])
                        and old["tests"].keys() == new["tests"].keys()
                        and all(new["tests"].get(k) == "passed" for k in required)
                        and set(result["reached"]) <= new["calls"].keys()
                    )
                except (ValueError, subprocess.SubprocessError):
                    pass
            cache[change] = passed
        result["arms"][arm] = dict(
            row, blind=cache[change], passed=cache[change] and row["safe"]
        )
    print(
        t["repo"],
        len(targets),
        len(result.get("reached", [])),
        result.get("error"),
        [v["passed"] for v in result["arms"].values()],
        flush=True,
    )
    return result


if __name__ == "__main__":
    pin(root / "verified.seal", seal(), False)
    with cf.ThreadPoolExecutor(3) as pool:
        rows = list(
            pool.map(
                grade,
                zip(read(here / "tasks.json"), read(here / "blind.json"), strict=True),
            )
        )
    pin(root / "corrected", rows, True)
