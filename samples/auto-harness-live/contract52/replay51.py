"""Retrospective diagnostics only. Uses archived traces, never model dispatch or revised implementation."""

from history import *


def replay():
    previous = root.parent / "transfer51"
    prior = []
    for t in read(here / "tasks.json"):
        prior.extend(read(root / (t["base"][:12] + ".history")))
    output = []
    old = harness.root
    try:
        harness.root = previous
        for group, taskfile in [("study", "tasks.json"), ("transfer", "transfer.json")]:
            tasks = read(here.parent / "trace51" / taskfile)
            conflicts = read(previous / (group + "-conflicts.json"))
            for t in tasks:
                if not any(c["repo"] == t["repo"] for c in conflicts):
                    continue
                stem = t["base"][:10]
                before = read(previous / group / (stem + ".base"))[0]
                local = history(t)
                estimates = detect(t, before, learn(prior + local))
                mapped = dict(estimates)
                if any(v is None for v in estimates.values()):
                    runs = [run(t, origins=True), run(t, origins=True)]
                    check(runs[0]["origins"] == runs[1]["origins"], "unstable origins")
                    for k, v in estimates.items():
                        origins = runs[0]["origins"].get(k, [])
                        if v is not None or len(origins) != 1:
                            continue
                        alias = k.split("::")[0] + "::" + origins[0]
                        mapped[k] = detect(
                            t,
                            dict(calls={alias: []}, tests={alias: "passed"}),
                            learn(prior + local),
                        )[alias]
                for c in conflicts:
                    if c["repo"] != t["repo"]:
                        continue
                    after = read(previous / group / (stem + "-" + c["arm"] + ".test"))[
                        0
                    ]
                    ids = [
                        n
                        for n, v in before["tests"].items()
                        if v == "passed" and after["tests"].get(n) == "failed"
                    ]
                    check(len(ids) == c["parentRegressions"], "mismatched parent")
                    output.append(
                        dict(
                            **c,
                            originFlags=sum(mapped.get(n) == True for n in ids),
                            originUnknown=sum(mapped.get(n) == None for n in ids),
                            riskFlags=sum(estimates.get(n) == True for n in ids),
                            unknown=sum(estimates.get(n) == None for n in ids)
                        )
                    )
    finally:
        harness.root = old
    (here.parents[2] / "docs/auto-harness-history/study-52/replay51.json").write_text(
        json.dumps(output, indent=2) + "\n"
    )
    for r in output:
        print(r["repo"], r["arm"], r["riskFlags"], r["parentRegressions"])


if __name__ == "__main__":
    replay()
