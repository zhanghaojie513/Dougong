"""Prequential experiment. Shadow comparisons are charged separately from warm dispatch."""

from evaluate import *


def context(t, a, b):
    if obs(a) != obs(b):
        return
    for loc, values in a["examples"]:
        if [loc, values] not in b["examples"]:
            continue
        path, num = loc.rsplit(":", 1)
        if path != t["path"]:
            continue
        lines = git(t, "show", t["base"] + ":" + path).decode().splitlines()
        return dict(caller=lines[int(num) - 1].strip()[:180], sample=values)


def main(tasks):
    history = []
    for i, t in enumerate(tasks):
        stem = t["base"][:10]
        decision = dict(
            family=t["repo"], history=history, debt=0, remaining=len(tasks) - i
        )
        mode = "edit" if sdk(**decision) else "whole"
        pin(study / (stem + ".choice"), dict(**decision, mode=mode), True)
        base = study / (stem + ".base")
        if not base.exists():
            pin(base, [run(t), run(t)], True)
        evaluate(t, "adaptive", mode, context(t, *read(base)))
        d, e = [evaluate(t, m, m) for m in ("whole", "edit")]
        if not d["unknown"] + e["unknown"]:
            history.append(
                dict(
                    Family=t["repo"],
                    DirectTokens=d["tokens"],
                    AlternativeTokens=e["tokens"],
                    DirectPreserved=d["Preserved"],
                    AlternativePreserved=e["Preserved"],
                )
            )
    pin(
        study / "seal",
        {p.name: digest(read(p)) for p in study.iterdir() if p.name != "seal"},
        True,
    )


if __name__ == "__main__":
    main(read(home / "tasks.json"))
