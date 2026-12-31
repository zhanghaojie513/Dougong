"""Blind assessment only. No model calls, no loading the upstream implementation."""

from evaluate import *


def assess(t):
    stem = t["base"][:10]
    base = read(study / (stem + ".base"))[0]
    result = dict(
        repo=t["repo"], tests=len(base["tests"]), covered=len(base["calls"]), arms={}
    )
    try:
        before = run(t, blind=True)
        repeat = run(t, blind=True)
        targets = [
            k
            for k, v in before["tests"].items()
            if v == "failed"
            and k in before["calls"]
            and base["tests"].get(k) != "failed"
        ]
        check(obs(before) == obs(repeat), "unstable oracle")
        result["targets"] = targets
    except (ValueError, subprocess.SubprocessError) as e:
        result["error"] = str(e)[:100]
        targets = []
    for arm in ["whole", "edit", "adaptive"]:
        value = read(study / (stem + "-" + arm + ".eval"))
        result["arms"][arm] = value
        value["passed"] = False
        if not targets or not value["Preserved"]:
            continue
        response = read(sorted(study.glob(stem + "-" + arm + "-*.json"))[-1])
        change = patch(t, value["mode"], response)
        check(change and digest(change) == value["patch"], "change")
        try:
            a, b = run(t, change, True), run(t, change, True)
            value["passed"] = (
                obs(a) == obs(b)
                and a["tests"].keys() == before["tests"].keys()
                and all(a["tests"][k] == "passed" and k in a["calls"] for k in targets)
                and all(
                    a["tests"][k] == "passed"
                    for k, v in before["tests"].items()
                    if v == "passed"
                )
            )
        except (ValueError, subprocess.SubprocessError):
            pass
    print(
        t["repo"],
        result.get("error"),
        len(targets),
        [v["passed"] for v in result["arms"].values()],
        flush=True,
    )
    return result


if __name__ == "__main__":
    for name, h in read(study / "seal").items():
        check(digest(read(study / name)) == h, name)
    results = [
        assess(t)
        for t in read(home / ("tasks.json" if batch == "study" else "transfer.json"))
    ]
    (
        root / ("results.json" if batch == "study" else "transfer-results.json")
    ).write_text(json.dumps(results, indent=2) + "\n")
