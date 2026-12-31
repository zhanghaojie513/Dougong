"""Prepare read-only SDK replay of an already metered candidate, including file omissions."""

from audit58 import *


def prepare(t):
    d = job(t)
    if not (d / "audit").exists():
        return
    p = dict(t, plain_assertions=True)
    batch = read(d / "audit")
    ordinary = read(d / "before")
    selected = {s["key"] for s in read(d / "surface")["slots"]}
    # Record application-wide evidence coverage separately from the localized contract.
    all_sites = []
    for i in range(2):
        raw = run(p, origins=True)
        check(observe(t, raw, ordinary, selected) == batch["Original"], "baseline")
        all_sites.append(
            extract(t, raw, {m for sites in raw["sites"].values() for _, _, m in sites})
        )
    check(all_sites[0] == all_sites[1], "claims")
    pin(
        d / "coverage",
        dict(
            literal=len(all_sites[0]),
            local=len(batch["Assertions"]),
            failed=sum("Failure" in a for a in all_sites[0]),
        ),
        True,
    )
    row = read(d / "online.row")
    pin(d / "checked", dict(sdk=row), True)
    if not row["files"] or not any(
        x["Failure"] and x["Covered"] for x in batch["Original"]
    ):
        return
    change, methods = patch(t, row["mode"], read(d / "online.answer"))
    pin(d / "methods", methods, True)

    def trace(files):
        return [observe(t, x, ordinary, selected) for x in stable_run(p, files)]

    patched = trace(change)
    restored = observe(t, run(p, origins=True), ordinary, selected)
    pin(d / "plainpatch", patched + [restored], True)
    if len(change) > 1:
        pin(
            d / "omitted",
            {
                k: trace({n: diff for n, diff in change.items() if n != k})
                for k in change
            },
            True,
        )


if __name__ == "__main__":
    with cf.ThreadPoolExecutor(3) as pool:
        list(pool.map(prepare, read(folder / "cohort.json")))
