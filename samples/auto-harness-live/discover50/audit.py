"""Post-freeze scoring and unique request accounting for every experiment."""

from trial import *
from grade import grade
from revise import reroute
from consensus import review
from reconcile import learn


def summarize(write):
    reroute(False)
    review(False)
    learn(False)
    grade(False)
    main = read(report / "report.json")
    rows = main["rows"]
    attempts = [b for r in rows for a in r["bills"].values() for b in a]
    development = [b for r in rows[:3] for a in r["bills"].values() for b in a]
    programs = []
    for i in range(3):
        for name, key in [
            ("revised", "calls"),
            ("cross", "bills"),
            ("rebuilt", "bills"),
        ]:
            result = read(run / f"{name}-{i}")
            attempts += result[key]
            development += result[key]
            tests = joint(*result["checks"]) if name == "revised" else result["tests"]
            ref = source(tasks[i], read(home / "blind.json")[i]["fix"])
            programs.append(
                dict(
                    index=i,
                    stage=name,
                    examples=len(tests),
                    oracleMatches=passes(ref, tests) if tests else None,
                    flags=result["flags"],
                )
            )
    stages = {}
    for file in ["fresh", "cross-held", "final-held"]:
        held = read(run / file)
        bits = []
        for i, r in enumerate(held, 3):
            check(i == r["index"], "order")
            t = tasks[i]
            b = read(home / "blind.json")[i]
            try:
                truth = source(t, b["fix"])
            except (ValueError, SyntaxError):
                truth = None
            xs = b["inputs"]
            y = probe(truth, xs)
            check(digest(y) == rows[i]["reference"], "reference drift")
            bits.append(int(rows[i]["valid"] and passes(r["patch"], list(zip(xs, y)))))
        bills = sum([x["bills"] for x in held], [])
        attempts += bills
        stages[file] = dict(
            bits=bits,
            correct=sum(bits),
            rounds=[sum(bits[i : i + 3]) for i in (0, 3, 6)],
            choices=[x["route"] for x in held],
            patches=[digest(x["patch"]) for x in held],
            bills=bills,
            usage=measure(bills),
        )
    unique = {b["id"]: b for b in attempts}
    check(all(b == unique[b["id"]] for b in attempts), "id conflict")
    check(
        set(unique)
        == {p.stem for p in run.glob("*.start")}
        == {p.stem for p in run.glob("*.json")},
        "unexpected or missing dispatch",
    )
    last = stages["final-held"]
    last["withTraining"] = measure(development + last["bills"])
    check(
        all(b.get("model") in (models[1], None) for b in unique.values()), "model drift"
    )
    extra = {
        k: v
        for k, v in unique.items()
        if k not in {b["id"] for r in rows for a in r["bills"].values() for b in a}
    }
    audit = dict(
        development=measure(development),
        stages=stages,
        programs=programs,
        extra=extra,
        history=[read(run / f"final-g{g}") for g in range(1, 4)],
        total=measure(list(unique.values())),
        reasons=[b["id"] for b in unique.values() if b.get("stop") != "end_turn"],
        seals=[read(run / p) for p in ["revision-seal", "cross-seal", "last-seal"]],
    )
    pin(report / "audit.json", audit, write)
    print(audit["total"], audit["reasons"], audit["development"])
    for k, v in stages.items():
        print(k, v["bits"], v["usage"])
    print(programs)


if __name__ == "__main__":
    summarize(sys.argv[1] == "record")
