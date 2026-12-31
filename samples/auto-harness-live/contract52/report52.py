"""Offline report, including SDK parity and incremental cost. Never used by learning."""

from seal import *


def fit(rows):
    payload = [dict(Features=x, Changed=y) for _, x, y in rows]
    model = json.loads(
        subprocess.check_output(
            ["dotnet", dll, "repository-test-history"], input=encode(payload)
        )
    )
    rule = None if model["Feature"] is None else [model["Feature"], model["Threshold"]]
    check(rule == learn(rows), "SDK mismatch")
    return rule


def costs(bills):
    return sum(r.get("input", 0) + r.get("output", 0) for r in bills)


def metrics(labels, est):
    return dict(
        tp=sum(v and est.get(k) == True for k, v in labels.items()),
        fp=sum(not v and est.get(k) == True for k, v in labels.items()),
        fn=sum(v and est.get(k) == False for k, v in labels.items()),
        tn=sum(not v and est.get(k) == False for k, v in labels.items()),
        unknown=sum(est.get(k) is None for k in labels),
    )


def report():
    verify()
    out = here.parents[2] / "docs/auto-harness-history/study-52"
    out.mkdir(exist_ok=True)
    scores = read(root / ("holdout-blind.json" if holdout else "blind.json"))
    history = []
    if holdout:
        for t in development:
            history += read(root / (t["base"][:12] + ".history"))
    rows = []
    for t, result in zip(tasks, scores, strict=True):
        check(t["repo"] == result["repo"], "order")
        stem = t["base"][:12]
        records = read(root / (stem + ".history"))
        history += records
        base = read(study / (stem + "parent.runs"))[0]
        risk = read(study / (stem + ".assessment"))
        check(risk["rule"] == fit(history), "rule")
        labels = result["labels"]
        row = dict(
            repo=t["repo"],
            parentTests=len(base["tests"]),
            covered=len(base["calls"]),
            matched=len(labels),
            changed=[k for k, v in labels.items() if v],
            targetCount=len(result["targets"]),
            historyExamples=len(records),
            historyHash=digest(records),
            split=risk["rule"],
            arms={},
            review={},
            metrics={},
        )
        for k in ["localOnly", "priorOnly", "estimates"]:
            row["metrics"][k] = metrics(labels, risk[k])
        for m in [*modes, "adaptive"]:
            arm = read(study / (stem + m + ".result"))
            score = result["arms"][m]
            row["arms"][m] = dict(
                **arm,
                **score,
                tokens=costs(arm["bills"]),
                strict=arm["retained"] and score["passed"]
            )
        for k in ["review", "control"]:
            if risk[k]:
                row["review"][k] = dict(
                    tokens=costs(risk[k]["bills"]),
                    bills=risk[k]["bills"],
                    parsed=len(risk[k]["labels"]),
                )
        if not holdout:
            forecast = read(root / "forecast" / (stem + ".forecast"))
            row["review"]["forecast"] = dict(
                tokens=costs(forecast["bills"]),
                bills=forecast["bills"],
                parsed=forecast["suspects"] is not None,
            )
            row["metrics"]["forecast"] = metrics(
                labels,
                (
                    {k: k in forecast["suspects"] for k in labels}
                    if forecast["suspects"] is not None
                    else {}
                ),
            )
        rows.append(row)
    for key in rows[0]["metrics"]:
        print(
            key,
            {
                x: sum(r["metrics"][key][x] for r in rows)
                for x in rows[0]["metrics"][key]
            },
        )
    for i in range(0, len(rows), 3):
        for m in [*modes, "adaptive"]:
            arms = [r["arms"][m] for r in rows[i : i + 3]]
            print(
                i,
                m,
                sum(a["passed"] for a in arms),
                sum(a["strict"] for a in arms),
                sum(a["tokens"] for a in arms),
                [a["mode"] for a in arms],
            )
        print(
            "reviews",
            sum(
                r["review"].get("review", {}).get("tokens", 0) for r in rows[i : i + 3]
            ),
        )
    for k in ["control", "review", "forecast"]:
        print(k, sum(r["review"].get(k, {}).get("tokens", 0) for r in rows))
    (out / (study.name + ".json")).write_text(json.dumps(rows, indent=2) + "\n")


if __name__ == "__main__":
    report()
