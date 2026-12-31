"""Offline scoring. No optimizer calls and no post-snapshot test or source access."""

from bridge import *
from localize import locations

report = here.parents[2] / "docs/auto-harness-history/study-55"


def records(phase):
    return [
        json.loads(s)
        for s in (campaign / (phase + ".log")).read_text().splitlines()
        if s.startswith("{")
    ]


def stable(t, code):
    a = run(t, code)
    b = run(t, code)
    check(a["tests"] == b["tests"] and a["failures"] == b["failures"], "unstable audit")
    return a


def grade(i):
    t = tasks[i]
    old = stable(t, None)
    check(
        next(locations(dict(t, path="scan.py", name="scan"), old)) == t, "localization"
    )
    check(old["tests"][t["test"]] == "failed", "no failure")
    hidden = set(old["tests"]) - {e["Id"] for e in events(t, old)}
    rows = []
    for phase in ["control", "sdk", "frozen"]:
        for row in records(phase):
            if row.get("id") != str(i):
                continue
            key = row["key"]
            r = read(out / (key + ".json"))
            code = patch(t, "edit", r)
            check((digest(code) if code else None) == row["r"]["change"], "patch drift")
            new = stable(t, code) if code else old
            passed = new["tests"].get(t["test"]) == "passed"
            lost = {
                k
                for k, v in old["tests"].items()
                if v == "passed" and new["tests"].get(k) != "passed"
            }
            ok = passed and not lost and new["tests"].keys() == old["tests"].keys()
            check(
                r["model"] == models[1]
                and r["input"] == row["r"]["input"]
                and r["output"] == row["r"]["output"],
                "receipt",
            )
            rows.append(
                dict(
                    row,
                    model=r["model"],
                    receipt=digest(r),
                    target=passed,
                    lost=len(lost),
                    hiddenLost=len(lost & hidden),
                    success=ok,
                )
            )
    return dict(repo=t["repo"], tests=len(old["tests"]), hidden=len(hidden), rows=rows)


def main():
    j = read(campaign / "journal.json")
    check(j["stage"] == "finished", "incomplete")
    with cf.ThreadPoolExecutor(3) as pool:
        results = list(pool.map(grade, range(len(tasks))))
    plans = [
        dict(x, receipt=digest(read(out / (x["key"] + ".json"))))
        for x in records("sdk")
        if "plan" in x
    ]
    rows = [r for g in results for r in g["rows"]]
    check(
        {r["key"] for r in rows + plans}
        == {p.stem for p in out.glob("*.start")}
        == {p.stem for p in out.glob("*.json")},
        "unbilled",
    )
    check(
        sum(x["plan"] for x in plans)
        + sum(
            r["r"]["input"] + r["r"]["output"]
            for r in rows
            if r["key"].startswith("sdk")
        )
        == j["tokens"],
        "meter drift",
    )
    for r in rows:
        if r["key"].startswith("sdk"):
            e = next(t["result"] for t in j["trials"] if t["id"] == r["TrialId"])
            r["decision"] = e["feedback"]
        else:
            r["decision"] = next(
                t["Feedback"]
                for t in records(r["key"].split("-")[0])
                if t.get("EvidenceId") == r["TrialId"]
            )
        print(r["key"], r["id"], r["decision"], r["target"], r["lost"], r["success"])
    report.mkdir(exist_ok=True)
    pin(
        report / "results.json",
        dict(
            run=j["id"],
            tokens=j["tokens"],
            plans=plans,
            rounds=[
                {k: v for k, v in r.items() if k != "hypothesis"} for r in j["rounds"]
            ],
            results=results,
        ),
        True,
    )


if __name__ == "__main__":
    main()
