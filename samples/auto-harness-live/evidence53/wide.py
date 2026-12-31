"""Post-hoc preservation audit of blind successes on all conventionally named test files."""

from trial import *


def wide(pair):
    t, r = pair
    winning = [k for k, v in r["arms"].items() if v["passed"]]
    paths = sorted(
        p
        for p in git(t, "ls-tree", "-r", "--name-only", t["base"]).decode().splitlines()
        if re.fullmatch(r"[\w./-]+\.py", p)
        and re.fullmatch(r"test.*\.py|.*_test\.py|tests\.py", Path(p).name)
    )
    if not winning:
        return
    result = dict(repo=t["repo"], files=len(paths), arms={})
    task = dict(t, suite=paths)
    try:
        check(paths, "no tests")
        base = observe(task)
        result["total"] = len(base["tests"])
        green = {n for n, v in base["tests"].items() if v == "passed"}
        result["green"] = len(green)
        for arm in winning:
            row = r["arms"][arm]
            resp = read(out / (t["base"][:12] + "-" + arm + ".response"))
            change = decode(t, row["mode"], resp)
            check(change and digest(change) == row["patch"], "patch")
            new = observe(task, change)
            result["arms"][arm] = dict(
                lost=sorted(n for n in green if new["tests"].get(n) != "passed"),
                same_collection=base["tests"].keys() == new["tests"].keys(),
            )
    except (ValueError, subprocess.SubprocessError) as e:
        result["error"] = type(e).__name__
    print(result, flush=True)
    return result


if __name__ == "__main__":
    pin(root / "verified.seal", seal(), False)
    with cf.ThreadPoolExecutor(3) as pool:
        results = list(
            pool.map(
                wide,
                zip(read(here / "tasks.json"), read(root / "corrected"), strict=True),
            )
        )
    pin(root / "wide2", [r for r in results if r], True)
