"""Post-seal diagnostic. No decisions or learning read these results."""

from evaluate import *


def failed(r):
    return {k for k, v in r["tests"].items() if v == "failed"}


def review(t, score):
    base = read(study / (t["base"][:10] + ".base"))[0]
    targets = set(score.get("targets", []))
    if not targets:
        return []
    before = run(t, blind=True)
    out = []
    cache = {}
    for arm, v in score["arms"].items():
        stem = t["base"][:10] + "-" + arm
        p = study / (stem + ".test")
        if v["Preserved"] or not p.exists():
            continue
        original = read(p)[0]
        regressions = failed(original) - failed(base)
        change = patch(t, v["mode"], read(sorted(study.glob(stem + "-*.json"))[-1]))
        check(digest(change) == v["patch"], "patch")
        if change not in cache:
            after = run(t, change, True)
            repeat = run(t, change, True)
            check(obs(after) == obs(repeat), "unstable")
            cache[change] = after
        after = cache[change]
        successes = {
            k
            for k in targets
            if after["tests"].get(k) == "passed" and k in after["calls"]
        }
        out.append(
            dict(
                repo=t["repo"],
                arm=arm,
                targets=len(targets),
                passed=len(successes),
                parentRegressions=len(regressions),
                overlap=len(targets & regressions),
                newBlindFailures=len(failed(after) - failed(before)),
            )
        )
    return out


if __name__ == "__main__":
    data = read(
        root / ("results.json" if batch == "study" else "transfer-results.json")
    )
    tasks = read(home / ("tasks.json" if batch == "study" else "transfer.json"))
    findings = []
    for t, row in zip(tasks, data, strict=True):
        if any(not v["Preserved"] for v in row["arms"].values()):
            findings += review(t, row)
    (root / (batch + "-conflicts.json")).write_text(
        json.dumps(findings, indent=2) + "\n"
    )
    print(findings)
