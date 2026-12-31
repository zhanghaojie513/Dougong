"""Recompute paired token totals. --export rebuilds sanitized data from local SDK journals."""
import json
import re
import sys
from hashlib import sha256
from pathlib import Path

here = Path(__file__).resolve().parent
results = here / "results.json"


def read(path):
    return json.loads(path.read_text())


def export():
    root = here.parents[2] / "artifacts/self60"
    data = {"expert": {}, "meta": {}}
    for file in sorted(root.glob("*/delivery/goals/*/result.json")):
        goal = read(file)
        name = goal["id"]
        if goal["meta"]:
            m = goal["meta"]
            v = m["validation"]
            checks = []
            for c in v["checks"]:
                row = {k: c[k] for k in ("phase", "name", "exitCode", "timedOut")}
                log = read(Path(c["logPath"]))["output"]
                if c["name"] in ("public-text", "reserved"):
                    row["summary"] = re.search(r"methods=\d+ cases=\d+ failures=\d+", log)[0]
                if c["name"] == "suite":
                    row["counts"] = re.findall(r"\[\+\d+/x\d+/\?\d+\]", log)
                checks.append(row)
            item = dict(stage=goal["stage"], commit=goal["commit"], tokens=m["usage"]["tokens"],
                        patch=v["patchHash"], checks=checks)
            receipt = Path(v["directory"]) / "pull-request.json"
            if receipt.exists():
                item["draft"] = read(receipt)
                assert item["draft"]["patchHash"] == item["patch"]
            data["meta"][name] = item
            continue
        e = goal["expert"]
        for journal in sorted((root / name).glob("store/runs/*/journal.json")):
            j = read(journal)
            val = {t["id"] for t in j["plan"]["validationTasks"]}
            transfer = j["id"] != e["evaluation"]["runId"]
            rows = []
            for t in j["trials"]:
                r = t["result"]
                rows.append(dict(task=t["taskId"], repeat=t["repeat"], version=t["version"]["contentHash"],
                                 split="transfer" if transfer else "held" if t["taskId"] in val else "dev",
                                 passed=r["passed"], tokens=r["metrics"]["usage"]["tokens"],
                                 seconds=r["metrics"]["elapsedSeconds"]))
            item = dict(id=j["id"], total=j["tokens"], original=j["result"]["original"]["contentHash"],
                        trials=rows, planning=[] if transfer else
                        [dict(tokens=p["usage"]["tokens"], rejected=p["rejection"]) for p in e["planning"]])
            if e["package"]:
                package = Path(e["package"])
                item["package"] = sha256(package.read_bytes()).hexdigest().upper()
                assert item["package"] == e["packageHash"]
                item["candidate"] = e["activation"]["version"]["contentHash"]
            data["expert"][name + ("-transfer" if transfer else "")] = item
    consumer = read(root / "inventory03/consumer.json")
    data["consumer"] = dict(passed=consumer["passed"], tokens=sum(consumer["Bills"]),
                            version=consumer["version"]["ContentHash"])
    results.write_text(json.dumps(data, indent=2) + "\n")


if "--export" in sys.argv:
    export()
data = read(results)
for name, run in data["expert"].items():
    planning = sum(p["tokens"] for p in run["planning"])
    assert run["total"] == planning + sum(t["tokens"] for t in run["trials"])
    print(name, run["total"], "planning", planning)
    for group in ("dev", "held", "transfer"):
        trials = [t for t in run["trials"] if t["split"] == group]
        if not trials:
            continue
        pairs = []
        for version in (run["original"], run.get("candidate")):
            rows = [t for t in trials if t["version"] == version]
            if rows:
                pairs.append(sorted((t["task"], t["repeat"]) for t in rows))
                print(group, version[:8], sum(t["passed"] for t in rows), "/", len(rows),
                      sum(t["tokens"] for t in rows), round(sum(t["seconds"] for t in rows), 2))
        if run.get("candidate"):
            assert len(pairs) == 2 and pairs[0] == pairs[1]
assert data["consumer"]["version"] == data["expert"]["inventory03"]["candidate"]
print("total", sum(r["total"] for r in data["expert"].values()) +
      sum(r["tokens"] for r in data["meta"].values()) + data["consumer"]["tokens"])
