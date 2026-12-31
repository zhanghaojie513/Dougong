"""Replay repeatedly measured, unmodified repository snapshots through the SDK evaluator."""

from exact import *

data = []
for t, claims in zip(
    read(folder / "tasks.json") + read(folder / "additional.json"),
    read(root / "claims"),
    strict=True,
):
    check(t["repo"] == claims["repo"], "origin")
    old = read(run_dir(t) / "old")

    def baseline(assertions):
        return dict(
            Snapshot=t["base"],
            Target=digest(t),
            TestTree=digest(t["suite"]),
            Change="",
            Assertions=assertions,
            Events=[
                dict(
                    Id=k,
                    Covered=k in old["calls"],
                    Outcome=v,
                    Changed=False,
                    Failure="",
                )
                for k, v in old["tests"].items()
            ],
        )

    data.append([baseline(claims[k]) for k in ["first", "second"]])
print(json.dumps(data))
