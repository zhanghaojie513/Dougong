"""Recompute the published comparisons offline without model credentials or repositories."""

import json
from pathlib import Path

directory = Path(__file__).resolve().parents[3] / "docs/auto-harness-history/study-55"


def load(name):
    return json.loads((directory / (name + ".json")).read_text())


def require(condition):
    if not condition:
        raise ValueError("inconsistent receipts")


def compare(rows):
    yes = sum(p and ok for p, ok in rows)
    no = sum(not p and not ok for p, ok in rows)
    return dict(
        accepted=yes,
        rejected=no,
        false_accept=sum(p and not ok for p, ok in rows),
        false_reject=sum(not p and ok for p, ok in rows),
    )


def main():
    j = load("results")
    groups = j["results"]
    rows = [x for g in groups for x in g["rows"]]
    all_calls = rows + j["plans"]
    require(len({x["key"] for x in all_calls}) == len(all_calls) == 26)
    require(len({x["receipt"] for x in all_calls}) == len(all_calls))
    require(len(groups) == 6 and len({g["repo"] for g in groups}) == 6)
    print(
        "tests",
        sum(g["tests"] for g in groups),
        "withheld",
        sum(g["hidden"] for g in groups),
    )
    for arm in ("control", "sdk", "frozen"):
        trials = [r for r in rows if r["key"].startswith(arm + "-")]
        tokens = sum(r["r"]["input"] + r["r"]["output"] for r in trials)
        if arm == "sdk":
            require(tokens + sum(p["plan"] for p in j["plans"]) == j["tokens"])
        else:
            require(sorted(int(r["id"]) for r in trials) == list(range(6)))
        print(
            arm,
            tokens,
            compare(
                [(r["decision"] == "reproduced-repair", r["success"]) for r in trials]
            ),
        )
    (paired,) = load("paired")
    (earlier,) = load("parent")
    require(earlier["rows"] == paired["rows"][:2])
    decisions = load("decisions")
    score = {x["Receipt"]: x for x in decisions}
    require(
        len(score) == len(decisions) == 9
        and set(score) == {r["receipt"] for r in paired["rows"]}
    )
    for arm in ("direct", "trace", "inverse"):
        trials = [r for r in paired["rows"] if r["arm"].startswith(arm)]
        require(len(trials) == 3)
        checks = []
        for r in trials:
            d = score[r["receipt"]]
            require(d["Arm"] == r["arm"])
            ok = (
                r["regressionTest"]
                and r["hidden"] == paired["sizes"]
                and not (r["lost"] or r["regressions"])
            )
            checks.append((d["Passed"], ok))
        print(arm, sum(r["tokens"] for r in trials), compare(checks))


if __name__ == "__main__":
    main()
