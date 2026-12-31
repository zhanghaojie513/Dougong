"""Publish redacted observations and per-attempt charges, never prompts, source or credentials."""

from harness import *

out = home.parents[2] / "docs/auto-harness-history/study-51"
out.mkdir(exist_ok=True)
for group, filename in [
    ("study", "results.json"),
    ("transfer", "transfer-results.json"),
]:
    data = read(root / filename)
    tasks = read(home / ("tasks.json" if group == "study" else "transfer.json"))
    folder = root / group
    seal = read(folder / "seal")
    for task, row in zip(tasks, data, strict=True):
        check(task["repo"] == row["repo"], "order")
        stem = task["base"][:10]
        row["choice"] = read(folder / (stem + ".choice"))
        row["baselineFailures"] = sum(
            v == "failed" for v in read(folder / (stem + ".base"))[0]["tests"].values()
        )
        for arm, value in row["arms"].items():
            value["usage"] = []
            for p in sorted(folder.glob(stem + "-" + arm + "-*.json")):
                r = read(p)
                check(seal[p.name] == digest(r), "seal")
                value["usage"].append(
                    dict(
                        request=read(p.with_suffix(".start")),
                        response=digest(r),
                        **{k: v for k, v in r.items() if k != "text"}
                    )
                )
    (out / filename).write_text(json.dumps(data, indent=2) + "\n")
    print(
        group,
        sum(r["tests"] for r in data),
        sum(r["covered"] for r in data),
        sum(bool(r.get("targets")) for r in data),
    )
    for arm in data[0]["arms"]:
        vs = [row["arms"][arm] for row in data]
        print(
            arm,
            sum(v["passed"] for v in vs),
            sum(v["tokens"] for v in vs),
            sum(v["unknown"] for v in vs),
        )
