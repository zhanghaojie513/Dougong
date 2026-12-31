"""Offline check of published receipt identities, decision histories and scores."""

import json, hashlib, math
from pathlib import Path
from collections import Counter

folder = Path(__file__).resolve().parent
report = folder.parents[2] / "docs/auto-harness-history/study-57"


def read(p):
    return json.loads(p.read_bytes())


def digest(x):
    return hashlib.sha256(
        json.dumps(x, sort_keys=True, separators=(",", ":")).encode()
    ).hexdigest()


def check(ok):
    if not ok:
        raise ValueError("inconsistent study records")


def tokens(r):
    return r["input"] + r["output"]


def choose(history):
    def score(mode):
        selected = [r for r in history if r["Solver"] == mode]
        if not selected:
            return math.inf
        return (
            sum(r["Retained"] for r in selected)
            + math.sqrt(2 * math.log(len(history) + 1) * len(selected))
        ) / sum(r["Tokens"] for r in selected)

    return max(["single", "graph"], key=score)


def verify():
    data = read(report / "results.json")
    tasks = data["tasks"]
    source = read(folder / "tasks.json")
    ids = [t["base"] for t in tasks]
    check(len(set(ids)) == len(tasks) == 11)
    check(
        [t["repo"] for t in tasks]
        == [t["repo"] for t in source]
        == [
            x["repo"] for x in read(folder / "screen.json") if x["reason"] == "eligible"
        ]
    )
    for seq in [source, read(report / "blind.json"), read(report / "controls.json")]:
        check(ids == [t["base"] for t in seq])
    controls = read(report / "controls.json")
    relations = read(report / "relations.json")
    check(ids == [r["base"] for r in relations])
    print(
        "double edits",
        sum(c["applied"] for c in controls),
        "preserved and sensitive",
        sum(c.get("preserved", False) and (c.get("lost") or 0) > 0 for c in controls),
    )
    print("relations", sum((Counter(r["pairs"]) for r in relations), Counter()))
    allrows = [r for t in tasks for r in t["rows"].values()]
    check(len(allrows) == len({r["response"] for r in allrows}) == 45)
    for t in tasks:
        for name, r in t["rows"].items():
            check(r["arm"] == name and r["input"] > 0 and r["output"] > 0)
            check(
                not r["blind"]
                or t["stable"]
                and t["targets"] == r["solved"]
                and r["correctedFiles"] > 0
            )
            check(r["success"] == (r["retained"] and r["blind"]))
            check(r["correctedSuccess"] == (r["correctedRetained"] and r["blind"]))
    print(
        "all",
        len(allrows),
        sum(map(tokens, allrows)),
        "excluded",
        data["excludedCalls"],
        data["excludedTokens"],
    )
    print(
        "original tests",
        sum(t["old"] for t in tasks),
        "targets",
        sum(t["targets"] for t in tasks),
    )
    for k, seq in data["sdk"].items():
        check(ids == [x["id"] for x in seq])
        print(
            k,
            Counter(x["Feedback"] for x in seq),
            "sensitive repos",
            sum(x.get("ExecutionEvidence", {}).get("sensitive", 0) > 0 for x in seq),
            "cross-file repos",
            sum(x.get("ExecutionEvidence", {}).get("crossFile", 0) > 0 for x in seq),
        )
    for name in ["single", "graph", "online", "paired", "corrected", "lines"]:
        history = []
        batch = []
        for i, t in enumerate(tasks):
            corrected = name == "corrected"
            if name in data["choices"]:
                c = data["choices"][name][i]
                check(c["history"] == digest(history) and c["mode"] == choose(history))
                r = t["rows"]["online" if name == "online" else c["mode"]]
                check(
                    c["response"] == r["response"]
                    and r["mode"] == c["mode"]
                    and r["request"] == t["rows"][c["mode"]]["request"]
                )
            else:
                r = t["rows"][name]
            keep = r["correctedRetained" if corrected else "retained"]
            history.append(
                dict(
                    Family=t["repo"].split("/")[0].lower(),
                    Solver=r["mode"],
                    Tokens=tokens(r),
                    Retained=keep,
                )
            )
            batch.append(
                (
                    int(r["correctedSuccess" if corrected else "success"]),
                    tokens(r),
                    int(keep),
                )
            )

        def totals(part):
            return tuple(map(sum, zip(*part)))

        print(
            name,
            totals(batch),
            [totals(batch[i : i + 4]) for i in range(0, len(tasks), 4)],
            Counter(x["Solver"] for x in history),
        )


if __name__ == "__main__":
    verify()
