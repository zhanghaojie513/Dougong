"""Recover local outcomes without opening any scoring test or reading later code."""

from online import *
from delta import *

report = folder.parents[2] / "docs/auto-harness-history/study-57"


def original(t, mode, r):
    return line_patch(t, r) if mode == "lines" else try_patch(t, surface(t, mode), r)


def validate(t):
    d = job(t)
    controlled = {}
    for arm in [*modes, "lines", "sdk"]:
        if arm == "sdk" and not (d / "sdk.row").exists():
            continue
        r = read(d / (arm + ".answer"))
        row = read(d / (arm + ".row"))
        mode = row["mode"]
        request = line_payload(t) if mode == "lines" else payload(t, mode)
        check(
            row["arm"] == arm
            and row["response"] == digest(r)
            and row["request"]
            == digest(request)
            == read(d / (arm + ".intent"))["request"],
            "response",
        )
        check(
            all(row[k] == r[k] for k in ("input", "output", "model", "seconds")),
            "usage",
        )
        first = original(t, mode, r)
        check((len(first[0]) if first else 0) == row["files"], "patch drift")
        other = corrected(t, mode, r)
        if first:
            check(first == other, "changed valid edit")
        local = row["retained"]
        state = row["state"]
        if other and not first:
            try:
                result = execute(t, other[0])
                local = result["tests"] == read(d / "before")["tests"]
                state = "preserved" if local else "regression"
            except (ValueError, KeyError, subprocess.SubprocessError):
                state = "unresolved"
        controlled[arm] = dict(
            row,
            correctedState=state,
            correctedRetained=local,
            correctedFiles=len(other[0]) if other else 0,
            correctedFunctions=len(other[1]) if other else 0,
        )
    pin(d / "checked", controlled, True)
    print(
        t["repo"],
        [(k, x["correctedFunctions"]) for k, x in controlled.items()],
        flush=True,
    )


def freeze(tasks):
    history = []
    decisions = []
    for t in tasks:
        mode = choose(t, history)
        r = read(job(t) / "checked")[mode]
        decisions.append(
            dict(mode=mode, history=digest(history), response=r["response"])
        )
        history.append(
            dict(
                Family=t["repo"].split("/")[0].lower(),
                Solver=mode,
                Tokens=r["input"] + r["output"],
                Retained=r["correctedRetained"],
            )
        )
    pin(root / "corrected", decisions, True)
    files = [
        root / f
        for f in (
            "online",
            "paired",
            "corrected",
            "hidden",
            "sdk.json",
            "delta.json",
            "plain.json",
        )
    ]
    for t in tasks:
        d = job(t)
        files.extend(
            d / f
            for f in ["surface", "before", "repeat", "probes", "checked", "choice"]
        )
        files.extend(
            p
            for p in d.iterdir()
            if p.suffix in (".intent", ".answer", ".row")
            or p.name in ("causal", "plain", "patched", "methods", "plainpatch")
        )
    check(sum(p.suffix == ".answer" for p in files) == 45, "receipt count")
    return {str(p.relative_to(root)): digest(p.read_bytes().hex()) for p in files}


if __name__ == "__main__":
    tasks = read(folder / "tasks.json")
    if "--freeze" in sys.argv:
        pin(root / "frozen", freeze(tasks), True)
    else:
        for t in tasks:
            validate(t)
