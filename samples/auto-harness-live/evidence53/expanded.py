"""Repeat preservation checks in the extended environment. Bisect non-running parent suites."""

from trial import *


def audit(pair):
    t, r = pair
    winning = [k for k, v in r["arms"].items() if v["passed"]]
    if not winning:
        return
    paths = sorted(
        p
        for p in git(t, "ls-tree", "-r", "--name-only", t["base"]).decode().splitlines()
        if re.fullmatch(r"[\w./-]+\.py", p)
        and re.fullmatch(r"test.*\.py|.*_test\.py", Path(p).name)
    )
    result = dict(repo=t["repo"], files=len(paths), groups=[], excluded=[])

    def checkgroup(paths):
        task = dict(t, suite=paths)
        try:
            base = observe(task)
        except (ValueError, subprocess.SubprocessError):
            if len(paths) == 1:
                result["excluded"].extend(paths)
            else:
                checkgroup(paths[: len(paths) // 2])
                checkgroup(paths[len(paths) // 2 :])
            return
        green = {n for n, v in base["tests"].items() if v == "passed"}
        group = dict(paths=paths, green=len(green), total=len(base["tests"]), arms={})
        result["groups"].append(group)
        for arm in winning:
            row = r["arms"][arm]
            resp = read(out / (t["base"][:12] + "-" + arm + ".response"))
            change = decode(t, row["mode"], resp)
            check(change and digest(change) == row["patch"], "patch")
            try:
                new = observe(task, change)
                group["arms"][arm] = dict(
                    lost=sorted(n for n in green if new["tests"].get(n) != "passed"),
                    same_collection=base["tests"].keys() == new["tests"].keys(),
                )
            except (ValueError, subprocess.SubprocessError) as e:
                group["arms"][arm] = dict(error=type(e).__name__)
        print(t["repo"], len(paths), len(green), group["arms"], flush=True)

    if paths:
        checkgroup(paths)
    pin(root / (t["base"][:12] + ".wide"), result, True)
    return result


if __name__ == "__main__":
    pin(root / "verified.seal", seal(), False)
    harness.root = root / "extra"
    with cf.ThreadPoolExecutor(3) as pool:
        results = list(
            pool.map(
                audit,
                zip(read(here / "tasks.json"), read(root / "corrected"), strict=True),
            )
        )
    pin(root / "expanded", [r for r in results if r], True)
