"""Offline verification of transfer from an existing validated application bundle."""
from pathlib import Path
import hashlib
import json

if not __debug__:
    raise RuntimeError("Assertions required")
root = Path(__file__).resolve().parents[2] / "artifacts/auto-harness-sdk"
run = root / "frozen-transfer-v1"
source = root / "transfer-v1"
store = root / "api-v1/isolated"

def read(path):
    return json.loads(path.read_bytes())

def journal(key):
    return read(store / "runs" / key / "journal.json")

def digest(raw):
    return hashlib.sha256(raw).hexdigest().upper()

result = read(run / "result.json")
data = journal(result["RunId"])
parent = journal(data["parentRun"])
assert data["stage"] == parent["stage"] == "finished"
assert data["rounds"] == [] and data["result"]["rounds"] == 0
assert parent["result"]["outcome"] in (0, 1)
assert parent["plan"]["gates"] == data["plan"]["gates"]
for key in ["original", "candidate"]:
    version = parent["result"][key]
    assert version == data["result"][key]
    assert digest((store/"versions"/version["name"]/version["contentHash"]/"bundle.json").read_bytes()) == version["contentHash"]
plan = read(source/"plan.json")
assert read(source/"result.json")["Evaluation"]["TaskExecutions"] == 2
tasks = {x["Id"]: x["Prompt"] for x in plan["plan"]["ValidationTasks"]}
assert tasks == {x["id"]: x["prompt"] for x in data["plan"]["validationTasks"]}
assert set(plan["plan"]["ValidationEvidenceIds"]) == set(data["plan"]["validationEvidenceIds"])
totals = {}
for trial in data["trials"]:
    name = trial["taskId"]
    assert name in tasks
    raw = (source/"inputs"/(name+".json")).read_bytes()
    assert digest(raw) == plan["hashes"][name]
    report = read(run/"trials"/trial["id"]/"report.json")
    trace = report["run"]["Trace"]
    arm = "original" if trial["version"] == data["result"]["original"] else "candidate"
    assert trial["version"] == data["result"][arm]
    assert report["Version"]["ContentHash"] == trial["version"]["contentHash"]
    assert trace["Requests"] == len(report["Bills"]) <= 12
    [call] = trace["Calls"]
    assert call["Outcome"] == 0 and call["ToolId"] == "read_api_index"
    output = report["run"]["Output"]
    assert digest(output.encode()) == trace["OutputHash"]
    if trace["ProjectedTool"]:
        assert call["ContentHash"] == trace["OutputHash"]
    try:
        correct = json.loads(output) == json.loads(raw)
    except ValueError:
        correct = False
    metrics = trial["result"]["metrics"]
    assert trial["result"]["completed"] and trial["result"]["passed"] == correct
    assert metrics["usage"]["tokens"] == sum(report["Bills"])
    assert metrics["elapsedSeconds"] <= 420
    domain = data["plan"]["taskDomains"][name]
    group = totals.setdefault(domain, {}).setdefault(arm, {})
    assert name not in group
    group[name] = dict(passed=correct, seconds=metrics["elapsedSeconds"], tokens=sum(report["Bills"]))
assert set(totals) == {"finance", "payroll"}
for domain in totals.values():
    assert domain["original"].keys() == domain["candidate"].keys() and len(domain["original"]) == 2
    assert all(v["passed"] for v in domain["candidate"].values())
    for metric, limit in [("seconds",1.5), ("tokens",1.25)]:
        assert sum(v[metric] for v in domain["candidate"].values()) <= limit * sum(v[metric] for v in domain["original"].values())
assert sum(v["tokens"] for domain in totals.values() for arm in domain.values() for v in arm.values()) == result["KnownTokens"]
assert result["Outcome"] == data["result"]["outcome"] == 1
print(json.dumps(totals, indent=2))
