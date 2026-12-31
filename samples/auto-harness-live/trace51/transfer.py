"""Fresh repositories, prior shadow history only. No blind grades loaded."""

import os

os.environ["TRACE_BATCH"] = "transfer"
from online import *
from discover import discover


def prior():
    history = []
    prev = root / "study"
    for task in read(home / "tasks.json"):
        stem = task["base"][:10]
        d, e = [read(prev / (stem + "-" + m + ".eval")) for m in ("whole", "edit")]
        if not d["unknown"] + e["unknown"]:
            history.append(
                dict(
                    Family=task["repo"],
                    DirectTokens=d["tokens"],
                    AlternativeTokens=e["tokens"],
                    DirectPreserved=d["Preserved"],
                    AlternativePreserved=e["Preserved"],
                )
            )
    return history


def adaptive(t):
    inputs = {k: t[k] for k in ["repo", "base", "path", "name"]}
    discovery = discover(inputs)
    check(discovery and t["suite"] == [discovery["path"]], "not reproducible")
    decision = dict(family=t["repo"], history=prior(), debt=0, remaining=1)
    mode = "edit" if sdk(**decision) else "whole"
    stem = t["base"][:10]
    pin(
        study / (stem + ".choice"),
        dict(**decision, mode=mode, discovery=discovery),
        True,
    )
    base = study / (stem + ".base")
    if not base.exists():
        pin(base, [run(t), run(t)], True)
    evaluate(t, "adaptive", mode, context(t, *read(base)))


if __name__ == "__main__":
    tasks = read(home / "transfer.json")
    for t in tasks:
        adaptive(t)
        for mode in ["whole", "edit"]:
            evaluate(t, mode, mode)
    pin(
        study / "seal",
        {p.name: digest(read(p)) for p in study.iterdir() if p.name != "seal"},
        True,
    )
