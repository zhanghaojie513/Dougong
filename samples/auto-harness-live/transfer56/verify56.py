"""Recompute aggregate estimates entirely from published receipts."""

from pathlib import Path
from collections import Counter
import json, math

folder = Path(__file__).resolve().parent
report = folder.parents[2] / "docs/auto-harness-history/study-56"


def load(path):
    return json.loads(path.read_text())


def require(value):
    if not value:
        raise ValueError("inconsistent study records")


def tokens(r):
    return r["input"] + r["output"]


def compare(rows, base):
    pairs = [(g["rows"][base], g["rows"][2]) for g in rows]
    wins = sum(b["success"] and not a["success"] for a, b in pairs)
    losses = sum(a["success"] and not b["success"] for a, b in pairs)
    gains = [tokens(a) - tokens(b) for a, b in pairs]
    n = wins + losses
    p = min(1, 2 * sum(math.comb(n, i) for i in range(min(wins, losses) + 1)) / 2**n)
    return dict(
        wins=wins,
        losses=losses,
        ties=len(rows) - n,
        pairedP=p,
        saved=sum(gains),
        worstOmission=sum(gains) - max(gains),
    )


def summarize(groups):
    result = {}
    for i, name in enumerate(["direct", "brief", "online"]):
        rows = [r["rows"][i] for r in groups]
        result[name] = dict(
            passed=sum(r["success"] for r in rows),
            blind=sum(r["blind"] for r in rows),
            retained=sum(r["retained"] for r in rows),
            valid=sum(r["valid"] for r in rows),
            tokens=sum(map(tokens, rows)),
            requestSeconds=round(sum(r["seconds"] for r in rows), 2),
        )
    return dict(arms=result, vsDirect=compare(groups, 0), vsBrief=compare(groups, 1))


def main():
    study = load(report / "results.json")
    groups = study["results"]
    tasks = load(folder / "tasks.json") + load(folder / "additional.json")
    screen = load(folder / "screen.json")
    gate = load(report / "preflight.json")
    require(len(screen) == len({s["repo"].lower() for s in screen}) == 240)
    require(
        [s["repo"] for s in screen if s["reason"] in ("eligible", "budget")]
        == [t["repo"] for t in tasks]
    )
    require(
        len({t["base"] for t in tasks})
        == len({t["repo"].split("/")[0].lower() for t in tasks})
        == 29
    )
    receipts = set()
    for g, t, bill, check in zip(groups, tasks, study["ledger"], gate, strict=True):
        require(
            g["repo"] == t["repo"]
            and g["base"] == t["base"] == bill["id"] == check["id"]
        )
        require(g["reached"] > 0 and g["sensitive"] <= g["covered"] <= g["tests"])
        require([r["arm"] for r in g["rows"]] == ["direct", "brief", "online"])
        for r in g["rows"]:
            require(
                r["repo"] == t["repo"]
                and r["model"] == "glm-5.3-flash"
                and not r["error"]
                and min(r["input"], r["output"]) > 0
            )
            require(r["success"] == (r["retained"] and r["blind"]))
            receipts.add(r["receipt"])
        online = g["rows"][2]
        require(
            bill["candidateTokens"] == tokens(online)
            and bill["strategy"] == online["mode"] == g["choice"]["mode"]
        )
        require((bill["state"] == 1) == online["retained"])
    require(len(receipts) == 87)
    fixed = []
    for g, r in zip(groups, load(report / "replay.json"), strict=True):
        require(g["base"] == r["base"])
        (picked,) = [x for x in g["rows"][:2] if x["receipt"] == r["response"]]
        require(picked["mode"] == ("direct" if r["mode"] == "baseline" else r["mode"]))
        require((r["state"] == "Preserved") == picked["retained"])
        fixed.append(picked)
    for a, b in [(0, 18), (18, 29), (0, 29)]:
        subset = fixed[a:b]
        print(
            "paired replay",
            a,
            b,
            Counter(r["mode"] for r in subset),
            sum(r["success"] for r in subset),
            sum(tokens(r) for r in subset),
        )
    for arm in (0, 1):
        matched = [
            g["rows"]
            for g in groups
            if g["rows"][arm]["intent"] == g["rows"][2]["intent"]
        ]
        print(
            "same request",
            arm,
            len(matched),
            sum(tokens(m[arm]) - tokens(m[2]) for m in matched),
        )
    for k in (
        "tests",
        "covered",
        "sensitive",
        "changes",
        "overlap",
        "flipped",
        "sensitiveFlips",
        "targets",
        "reached",
    ):
        print(k, sum(g[k] for g in groups))
    print(Counter(c["Feedback"] for c in gate))
    for a, b in [(0, 6), (6, 12), (12, 18), (0, 18), (18, 29), (0, 29)]:
        print(a, b, summarize(groups[a:b]))


if __name__ == "__main__":
    main()
