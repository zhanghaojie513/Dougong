"""Grade the frozen choices only. Never pass later tests to a solver."""

from seal import *


def grade(pair):
    t, b = pair
    check(t["base"] == b["base"], "order")
    full = dict(t, **b)

    def replay(files=None):
        try:
            a, z = [run(full, blind=True, replacements=files) for _ in range(2)]
            if a["tests"] == z["tests"] and a["errors"] == z["errors"]:
                return a["tests"]
        except (ValueError, KeyError, subprocess.SubprocessError, OSError):
            pass
        return {}

    initial = replay()
    targets = set(b["targets"])
    stable = bool(targets) and all(initial.get(k) == "failed" for k in targets)
    required = targets | {k for k, v in initial.items() if v == "passed"}
    d = job(t)
    rows = read(d / "checked")
    cache = {}
    for arm, r in rows.items():
        patch = corrected(t, r["mode"], read(d / (arm + ".answer")))
        check((len(patch[0]) if patch else 0) == r["correctedFiles"], "patch drift")
        tests = {}
        if patch and stable:
            key = digest({p: v.hex() for p, (_, v) in patch[0].items()})
            if key not in cache:
                cache[key] = replay(patch[0])
            tests = cache[key]
            r["patch"] = key
        passed = {k for k, v in tests.items() if v == "passed"}
        ok = (
            stable
            and tests.keys() == initial.keys()
            and required <= passed
            and all(tests[k] == v for k, v in initial.items() if k not in required)
        )
        r.update(
            blind=ok,
            solved=len(targets & passed),
            success=ok and r["retained"],
            correctedSuccess=ok and r["correctedRetained"],
        )
    old = read(d / "before")
    print(t["repo"], stable, [(k, v["solved"]) for k, v in rows.items()], flush=True)
    return dict(
        base=t["base"],
        repo=t["repo"],
        old=len(old["tests"]),
        edges=sum(cross(e) for e in graph(old)[1]),
        stable=stable,
        targets=len(targets),
        suite=len(initial),
        rows=rows,
    )


if __name__ == "__main__":
    tasks = read(folder / "tasks.json")
    hidden = read(root / "hidden")
    frozen = read(root / "frozen")
    check(frozen == freeze(tasks), "seal")
    with cf.ThreadPoolExecutor(3) as pool:
        result = list(pool.map(grade, zip(tasks, hidden, strict=True)))
    check(frozen == freeze(tasks), "drift")
    report.mkdir(parents=True, exist_ok=True)
    pin(
        report / "blind.json",
        [dict(b, targets=digest(b["targets"])) for b in hidden],
        True,
    )
    bases = {t["base"] for t in tasks}
    extra = [
        read(p) for p in root.glob("work/*/single.row") if p.parent.name not in bases
    ]
    pin(
        report / "results.json",
        dict(
            frozen=digest(frozen),
            tasks=result,
            excludedTokens=sum(x["input"] + x["output"] for x in extra),
            excludedCalls=len(extra),
            choices={k: read(root / k) for k in ("online", "paired", "corrected")},
            sdk={k: read(root / (k + ".json")) for k in ("sdk", "delta", "plain")},
        ),
        True,
    )
