"""Only revised test files enter scoring after the global freeze."""

from experiment import *

arms = ["edit", "context", "online"]


def files():
    paths = [
        *[
            folder / n
            for n in [
                "experiment.py",
                "online.py",
                "score54.py",
                "sensitivity.py",
                "source54.py",
                "blind.json",
                "tasks.json",
            ]
        ],
        home / "worker.py",
        home / "harness.py",
        home / "dispatch.py",
        folder.parent / "evidence53/trial.py",
        folder.parent / "Program.cs",
        folder.parents[2] / "src/Dougong.Evolution/HarnessLearningRuntime.cs",
    ]
    for t in tasks:
        key = t["base"]
        paths.extend(root / (key + "." + s) for s in ("decision", "verdict", "parent"))
        for arm in arms:
            paths.extend(
                root / arm / (key + "." + s)
                for s in ("intent", "started", "response", "row", "execution")
            )
    paths.extend([root / "receipts15", root / "sensitivity15"])
    return {
        str(p.relative_to(folder.parents[2])): digest(p.read_bytes().hex())
        for p in paths
    }


def score(pair):
    t, blind = pair
    check(t["base"] == blind["base"], "base")
    task = dict(t, **blind)
    parent = base(t)
    result = dict(repo=t["repo"], base=t["base"], tests=len(parent["tests"]), arms={})
    try:
        paths = set(
            git(t, "ls-tree", "-r", "--name-only", t["base"]).decode().splitlines()
        )
        existing = [p for p in blind["tests"] if p in paths]
        before = observe(dict(t, suite=existing))["tests"] if existing else {}
        old = observe(task, blind=True)
        targets = {
            k
            for k, v in old["tests"].items()
            if v == "failed" and before.get(k) != "failed"
        }
        reached = targets & old["calls"].keys()
        required = targets | {k for k, v in old["tests"].items() if v == "passed"}
        result.update(targets=sorted(targets), reached=sorted(reached))
    except (ValueError, subprocess.SubprocessError) as e:
        result.update(error=type(e).__name__)
        reached = set()
    cache = {}
    for arm in arms:
        stem = root / arm / t["base"]
        row = read(stem.with_suffix(".row"))
        r = read(stem.with_suffix(".response"))
        change = patch(t, "edit", r)
        check(digest(change) == row["patch"] and digest(r) == row["response"], "patch")
        local = read(stem.with_suffix(".execution"))
        lost = (
            [
                k
                for k, v in parent["tests"].items()
                if v == "passed"
                and (
                    local["tests"].get(k) != "passed"
                    or k in parent["calls"]
                    and k not in local["calls"]
                )
            ]
            if local
            else None
        )
        preserved = lost == [] and local["tests"].keys() == parent["tests"].keys()
        if change not in cache:
            ok = False
            if change and reached:
                try:
                    candidate = observe(task, change, True)
                    ok = (
                        old["tests"].keys() == candidate["tests"].keys()
                        and reached <= candidate["calls"].keys()
                        and all(candidate["tests"][k] == "passed" for k in required)
                    )
                except (ValueError, subprocess.SubprocessError):
                    pass
            cache[change] = ok
        result["arms"][arm] = dict(
            row,
            valid=bool(local),
            preserved=preserved,
            lost=len(lost) if local else None,
            blind=cache[change],
            passed=cache[change] and preserved,
        )
    print(
        t["repo"],
        result.get("error"),
        len(reached),
        [x["passed"] for x in result["arms"].values()],
        flush=True,
    )
    return result


if __name__ == "__main__":
    pin(root / "seal", files(), "--seal" in sys.argv)
    if "--seal" not in sys.argv:
        with cf.ThreadPoolExecutor(3) as pool:
            rows = list(
                pool.map(score, zip(tasks, read(folder / "blind.json"), strict=True))
            )
        pin(root / "scores", rows, True)
