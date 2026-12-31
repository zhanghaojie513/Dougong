"""Post-hoc schema recovery, separate from frozen model decisions."""

from seal import *


def normalize(selected, response):
    names = [k.split("::", 1)[1] for k in selected]
    if response.get("stop") != "end_turn":
        return {}
    try:
        parsed = json.loads(response["text"])
        check(isinstance(parsed, list), "array")
        out = {}
        for item in parsed:
            if isinstance(item, dict):
                i, label, reason = item["test"], item["expect"], item["reason"]
            else:
                i, label, reason = item
            if isinstance(i, str):
                check(names.count(i) == 1, "ambiguous")
                i = names.index(i)
            check(
                type(i) == int and 0 <= i < len(selected) and selected[i] not in out,
                "index",
            )
            check(
                label in ("keep", "stale", "unknown")
                and isinstance(reason, str)
                and reason.strip(),
                "label",
            )
            out[selected[i]] = label
        check(len(selected) == len(out), "partial")
        return out
    except (TypeError, ValueError, KeyError):
        return {}


def assess():
    verify()
    for t in tasks:
        stem = t["base"][:12]
        base = read(study / (stem + "parent.runs"))[0]
        risk = read(study / (stem + ".assessment"))
        regressed = read(study / (stem + "adaptive.result"))["regressed"]
        other = set().union(
            *(read(study / (stem + m + ".result"))["regressed"] for m in modes)
        ) - set(regressed)
        for key, ids in [("review", regressed), ("control", other)]:
            if not ids:
                continue
            pool = sorted(
                k
                for k in base["calls"]
                if base["tests"].get(k) == "passed" and k not in ids
            )
            selected = sorted(set(ids).union(pool[:2]))
            r = read(study / (risk[key]["bills"][-1]["id"] + ".json"))
            labels = normalize(selected, r)
            print(
                t["repo"],
                key,
                len(ids),
                {
                    k: sum(labels.get(i) == k for i in ids)
                    for k in ["keep", "stale", "unknown", None]
                },
            )


if __name__ == "__main__":
    assess()
