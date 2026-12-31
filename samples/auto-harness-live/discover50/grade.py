"""Read the historical fix only after verifying the locked proposals and routes."""

from trial import *


def grade(write):
    results, routes = execute(False)
    rows = []
    for i, (r, b, t) in enumerate(
        zip(results, read(home / "blind.json"), tasks, strict=True)
    ):
        check(git(t, "rev-parse", b["fix"] + "^").strip() == t["base"], "parent")
        try:
            truth = source(t, b["fix"])
        except (ValueError, SyntaxError):
            truth = None
        xs = b["inputs"]
        before = probe(source(t, t["base"]), xs)
        expected = probe(truth, xs)
        pattern = "".join(
            "1" if encode(x) == encode(y) else "0"
            for x, y in zip(before or [], expected or [])
        )
        valid = set(pattern) == {"0", "1"}
        tests = joint(*r["checks"])
        passed = {
            a: bool(valid and passes(z, list(zip(xs, expected))))
            for a, z in r["patches"].items()
        }
        rows.append(
            dict(
                index=i,
                repo=t["repo"],
                pattern=pattern,
                valid=valid,
                reference=digest(expected),
                checks=[len(x) for x in r["checks"]],
                joint=bool(tests),
                oracleMatches=passes(truth, tests) if tests else None,
                verified=r["verified"],
                route=r["route"],
                passed=passed,
                patches={k: digest(v) for k, v in r["patches"].items()},
                bills=r["bills"],
            )
        )

    def ledger(row, arm):
        return row["bills"][arm] + (
            row["bills"]["discover"]
            if arm == "guided"
            else row["bills"].get("route-discover", []) if arm == "route" else []
        )

    def allcalls(data):
        return [b for r in data for a in r["bills"].values() for b in a]

    def score(choices, training):
        bits = [int(r["passed"][a]) for r, a in zip(rows[3:], choices, strict=True)]
        bills = allcalls(rows[:training]) + [
            b for r, a in zip(rows[3:], choices) for b in ledger(r, a)
        ]
        return dict(
            correct=sum(bits),
            rounds=[sum(bits[i : i + 3]) for i in range(0, 9, 3)],
            bits=bits,
            **measure(bills)
        )

    scores = {a: score([a] * 9, 3 if a == "route" else 0) for a in arms + ["route"]}
    for g, choices in enumerate(routes, 1):
        scores["replay" + str(g)] = score(choices, g)
    challenger = scores["route"]

    def beats(other):
        return (
            not challenger["unknown"]
            and not other["unknown"]
            and all(x > y for x, y in zip(challenger["rounds"], other["rounds"]))
            and all(x >= y for x, y in zip(challenger["bits"], other["bits"]))
            and challenger["correct"] * other["known"]
            > other["correct"] * challenger["known"]
        )

    eligible = all(r["valid"] for r in rows) and all(beats(scores[a]) for a in arms)
    data = dict(
        seal=seal(),
        locked=read(run / "lock-results"),
        rows=rows,
        routes=routes,
        scores=scores,
        total=measure(allcalls(rows)),
        eligible=eligible,
    )
    report.mkdir(exist_ok=True, parents=True)
    pin(report / "report.json", data, write)
    print(json.dumps(scores, indent=2))


if __name__ == "__main__":
    grade(sys.argv[1] == "record")
