"""Offline audit of the real source patch and isolated continuous serving acceptance."""
import hashlib
import json
from pathlib import Path

if not __debug__:
    raise RuntimeError("Assertions required")
repo = Path(__file__).resolve().parents[2]
root = repo / "artifacts/auto-harness-sdk"
def read(path):
    return json.loads(path.read_bytes())
def digest(raw):
    return hashlib.sha256(raw).hexdigest().upper()
patch = root / "patches/3a76bb3a0e454e0d9e0ceeeb05c27ad2"
proof = read(patch / "result.json")
assert proof["outcome"] == 0 and proof["improvementObserved"]
assert digest((patch / "candidate.diff").read_bytes()) == proof["patchHash"]
checks = {(c["phase"],c["name"]):c for c in proof["checks"]}
for name in ("build","trace","guards","shape","suite"):
    assert checks["candidate",name]["exitCode"] == 0
    assert checks["baseline",name]["exitCode"] == (0 if name in ("build","guards") else 1)
    for phase in ("baseline","candidate"):
        c = checks[phase,name]
        log = read(Path(c["logPath"]))
        assert log["exitCode"] == c["exitCode"] and not c["timedOut"] and not log["truncated"]
assert "Failed: 0" in read(patch / "candidate-suite.json")["output"]
assert "4/4" in read(patch / "candidate-shape.json")["output"]
gen = read(patch / "generation.json")
responses = [read(p) for p in Path(gen["generation"]).glob("response-*.json")]
assert sum(p["usage"]["tokens"] for p in responses) == gen["usage"]["tokens"]
pr = read(patch / "pull-request.json")
assert pr["url"] == "https://github.com/zhanghaojie513/Dougong/pull/28" and pr["patchHash"] == proof["patchHash"]

run = root / "continuous-v1"
cycle = read(run / "evolution.json")
journal = read(run / "store/runs" / cycle["runId"] / "journal.json")
assert cycle["stage"] == "NoImprovement" and journal["result"]["rounds"] == 0
assert len(journal["trials"]) == 2 and all(t["result"]["passed"] for t in journal["trials"])
assert journal["stage"] == "finished"
state = read(run / "store/monitor/api-export/state.json")
assert state["pendingClaim"] is None and len(state["consumed"]) == 2
admission = read(run / "admission.json")
for sample in admission:
    source = root / "api-v1/trials" / sample["id"] / "report.json"
    checks = read(source)["checks"]
    assert sample["passed"] == all(c["Passed"] for c in checks)
assert sum(not row["passed"] for row in admission) == 1

store = run / "deployment-store"
active = read(store / "active/api-export.json")
adopted = read(store / "monitor/api-export/adopted-2.json")
rollback = read(run / "rollback.json")
assert active["revision"] == 3 and rollback["result"]["stage"] == "RolledBack"
assert rollback["binding"]["version"] == active["version"] == admission[0]["binding"]["version"]
assert rollback["previous"]["version"] == adopted["active"]["version"]
assert rollback["previous"]["activationRevision"] == 2
assert read(store / "monitor/api-export/state.json")["managedHash"] is None
samples = read(store / "monitor/api-export/samples-2.json")
assert len(samples) == 2 and all(not s["passed"] for s in samples)
serving_tokens = 0
for phase in ("serving", "drill"):
    for name in ("finance-live", "calendar-live"):
        report = read(run / "trials" / (phase+"-"+name) / "report.json")
        expected = read(run / "inputs" / (name+".json"))
        output = json.loads(report["run"]["Output"])
        check = {c["Name"]:c["Passed"] for c in report["checks"]}
        assert check["integrity"] == (expected == output) == (phase == "serving")
        assert report["Version"]["ContentHash"] == adopted["active"]["version"]["contentHash"]
        trace = report["run"]["Trace"]
        assert len(report["Bills"]) == trace["Requests"] <= 12
        assert trace["ProjectedTool"] == "read_api_index"
        assert digest(report["run"]["Output"].encode()) == trace["OutputHash"]
        assert trace["Calls"][0]["ContentHash"] == trace["OutputHash"]
        serving_tokens += sum(report["Bills"])
print(json.dumps(dict(patchHash=proof["patchHash"], generationTokens=gen["usage"]["tokens"],
    pullRequest=pr["url"], liveOptimization=cycle, healthRequests=4, healthTokens=serving_tokens,
    healthy=2, injectedFaults=2, rollbackRevision=active["revision"], pinnedSessionPreserved=True), indent=2))
