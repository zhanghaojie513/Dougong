"""Independent grading. Read held-out test paths only after all receipts are sealed."""

from run58 import *
from study import collections

report = folder.parents[2] / "docs/auto-harness-history/study-58"


def seal(tasks):
    files = [root / "hidden", root / "sdk.json", folder / "cohort.json"] + [
        root / ("final-" + k) for k in ["single", "graph", "joint", "online", "paired"]
    ]
    for t in tasks:
        d = job(t)
        files.extend(
            [
                d / "before",
                d / "surface",
                d / ("audit" if (d / "audit").exists() else "abstain"),
            ]
        )
        files.extend(
            d / f
            for f in ("coverage", "checked", "methods", "omitted", "plainpatch")
            if (d / f).exists()
        )
        for arm in ["single", "graph", "joint", "online"]:
            row = read(d / (arm + ".row"))
            r = read(d / (arm + ".answer"))
            check(
                row["response"] == digest(r)
                and row["request"]
                == digest(payload(t, row["mode"]))
                == read(d / (arm + ".request")),
                "binding",
            )
            check(all(row[k] == r[k] for k in ["input", "output", "model"]), "usage")
            files.extend(d / (arm + "." + ext) for ext in ("answer", "request", "row"))
    return {
        str(p.relative_to(root)) if p.is_relative_to(root) else p.name: digest(
            p.read_bytes().hex()
        )
        for p in files
    }


def grade(pair):
    t, b = pair
    check(t["base"] == b["base"], "snapshot")
    full = dict(t, **b)
    d = job(t)
    targets = set(b["targets"])

    def test(delta=None):
        try:
            a, z = [run(full, blind=True, replacements=delta) for _ in range(2)]
            if a["tests"] == z["tests"] and a["errors"] == z["errors"]:
                return a
        except (ValueError, KeyError, OSError, subprocess.SubprocessError):
            pass
        return {"tests": {}, "errors": {}}

    old = test()
    initial = old["tests"]
    stable = bool(targets) and all(initial.get(k) == "failed" for k in targets)
    required = {k for k, v in initial.items() if v == "passed"} | targets

    def result(r):
        current = r["tests"]
        return (
            stable
            and current.keys() == initial.keys()
            and all(current[k] == "passed" for k in required)
            and all(
                current[k] == v and r["errors"].get(k) == old["errors"].get(k)
                for k, v in initial.items()
                if k not in required
            )
        )

    rows = {}
    for arm in ["single", "graph", "joint", "online"]:
        row = read(d / (arm + ".row"))
        edit = patch(t, row["mode"], read(d / (arm + ".answer")))
        check(row["files"] == (len(edit[0]) if edit else 0), "files")
        observed = test(edit[0]) if edit else dict(tests={}, errors={})
        passed = result(observed)
        ablations = []
        if edit and len(edit[0]) > 1 and stable:
            for path in sorted(edit[0]):
                partial = test({k: v for k, v in edit[0].items() if k != path})
                ablations.append(
                    bool(
                        partial["tests"].keys() == initial.keys()
                        and any(
                            partial["tests"][k] == "failed"
                            and partial["errors"].get(k) == old["errors"].get(k)
                            for k in targets
                        )
                    )
                )
        rows[arm] = dict(
            row,
            solved=sum(observed["tests"].get(k) == "passed" for k in targets),
            blind=passed,
            success=passed and row["state"] == "preserved",
            omissions=ablations,
        )
    before = read(d / "before")
    print(t["repo"], stable, [r["success"] for r in rows.values()], flush=True)
    return dict(
        base=t["base"],
        repo=t["repo"],
        coverage=read(d / "coverage") if (d / "coverage").exists() else None,
        targets=len(targets),
        stable=stable,
        tests=len(before["tests"]),
        failures=sum(v == "failed" for v in before["tests"].values()),
        executed=len(before["trace"]),
        rows=rows,
    )


if __name__ == "__main__":
    tasks = read(folder / "cohort.json")
    if "--seal" in sys.argv:
        for arm in ("single", "graph", "joint", "online", "paired"):
            pin(root / ("final-" + arm), play(tasks, arm), True)
        pin(root / "frozen", seal(tasks), True)
    else:
        frozen = read(root / "frozen")
        check(seal(tasks) == frozen, "seal")
        held = read(root / "hidden")
        with cf.ThreadPoolExecutor(3) as pool:
            results = list(pool.map(grade, zip(tasks, held, strict=True)))
        check(seal(tasks) == frozen, "drift")
        report.mkdir(exist_ok=True, parents=True)
        pin(
            report / "blind.json",
            [dict(x, targets=digest(x["targets"])) for x in held],
            True,
        )
        pin(
            report / "results.json",
            dict(
                tasks=results,
                sdk=read(root / "sdk.json"),
                prior=read(root / "prior.json"),
                choices={
                    arm: read(root / ("final-" + arm)) for arm in ("online", "paired")
                },
                seal=digest(frozen),
            ),
            True,
        )
