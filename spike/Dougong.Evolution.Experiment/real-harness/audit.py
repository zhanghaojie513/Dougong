"""Read-only audit of the frozen first real harness batch; never invokes a model.

Run from the repository root. Prints JSON; redirect to a separate audit receipt.
"""
import hashlib
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
BATCH = ROOT / "artifacts/auto-harness-real/20261210-013656-run-3317a519"
STORE = ROOT / "artifacts/auto-harness-real/bundles"


def read(path):
    return json.loads(path.read_text())


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest().upper()


def records(path):
    return [json.loads(line) for line in path.read_text().splitlines() if line.startswith("{")]


def usage(directory):
    traces = sorted(directory.glob("transport-*.json"))
    assert traces, directory
    total = 0
    for path in traces:
        trace = read(path)
        assert trace["HttpStatus"] == 200 and trace["HasTerminalSignal"]
        assert trace["SentThinkingType"] == "disabled"
        u = trace["UsageSnapshots"][-1]
        assert "input_tokens" in u and "output_tokens" in u
        total += sum(u.get(key, 0) for key in (
            "input_tokens", "output_tokens", "cache_read_input_tokens", "cache_creation_input_tokens"))
    return len(traces), total


plan = read(BATCH / "plan.json")
result = read(BATCH / "result.json")
claim = read(ROOT / "artifacts/auto-harness-real/batch-v1.claim.json")
assert Path(claim["Directory"]) == BATCH and claim["PlanHash"] == sha(BATCH / "plan.json")
for file, expected in plan["SourceHashes"].items():
    assert sha(BATCH / "feedback-source" / file) == expected
    assert sha(Path(plan["FeedbackSource"]) / file) == expected
feedback = records(BATCH / "feedback-source/host-task-result.feedback")[0]
assert "SOURCE=HOST_AUTOMATED_ACCEPTANCE, NOT HUMAN RATING" in feedback["note"]
source_records = records(BATCH / "feedback-source/repair/session.jsonl")
assert any(r["Kind"] == "RunFinished" and r["Payload"]["outcome"] == "Completed" for r in source_records)
assert any(r["Sequence"] == feedback["seq"] and r["Kind"] == "ModelResponse" for r in source_records)
assert plan["WorkItem"]["Route"] == 4 and plan["WorkItem"]["Outcome"] == 0
controls = read(BATCH / "controls.json")
assert controls["Passed"] and len(controls["Controls"]) == 24
assert all(c["Passed"] for c in controls["Controls"] + controls["Tools"])
assert len(controls["Tools"]) == 46
catalog_path = ROOT / "spike/Dougong.Evolution.Experiment/corpus-next/catalog.json"
assert sha(catalog_path) == plan["CatalogHash"]
catalog = {t["Id"]: t for t in read(catalog_path)["Tasks"]}
trials = []
for directory in sorted((BATCH / "trials").iterdir()):
    request = read(directory / "request.json")
    host = read(directory / "host-result.json")
    submitted = read(directory / "submission.json")
    profile = read(directory / "model-profile.json")
    task = catalog[request["TaskId"]]
    assert task["Split"] == "development"
    assert host["Result"]["Completed"] and not host["NativeCompletedFabricated"]
    assert submitted["Outcome"] == "Submitted" and not submitted["SkillLoaded"]
    decision = submitted["SubmissionDecision"]
    assert decision["Accepted"] and decision["Reason"] == "explicit-submission-committed"
    source = directory / "sealed-submission" / Path(task["TargetBefore"]["Path"]).name
    assert sha(source) == submitted["SourceHash"] == decision["SourceHash"]
    session = records(directory / "repair/session.jsonl")
    assert any(r["Kind"] == "ToolCallCompleted" and r["Payload"]["tool"] == "submit_source"
               and r["Payload"]["id"] == decision["InvocationId"]
               and r["Payload"]["outcome"] == "Succeeded"
               and json.loads(r["Payload"]["content"])["sourceHash"] == sha(source) for r in session)
    assert profile["HarnessVersion"] == result["Original"]
    assert profile["HarnessContext"] == {"ContextWindowTokens": 128000, "MaximumOutputTokens": 8192}
    assert profile["HarnessCompletion"]["RequiredChecks"] == ["compiled", "task"]
    assert profile["HarnessTools"]["AllowedToolIds"] == [
        "read_file", "search_source", "replace_lines", "replace_text", "build", "verify_examples", "apply_edits", "submit_source"]
    assert profile["Model"] == "mimo-v2.6-flash" and profile["ThinkingMode"] == "disabled"
    requests, tokens = usage(directory / "repair")
    assert tokens == host["Result"]["Metrics"]["Usage"]["Tokens"]
    for request_path in (directory / "repair").glob("request-*.json"):
        assert all(tool["Name"] != "skill" for tool in read(request_path)["Tools"])
    trials.append({"Task": request["TaskId"], "Passed": host["Result"]["Passed"],
                   "Requests": requests, "Tokens": tokens,
                   "Seconds": host["Result"]["Metrics"]["ElapsedSeconds"],
                   "SourceHash": sha(source),
                   "FailedChecks": [c["Name"] for c in host["Checks"] if not c["Passed"]]})
assert len(trials) == 4 and sum(t["Passed"] for t in trials) == 3
generation_requests, generation_tokens = usage(BATCH / "optimizer")
assert generation_requests == 1
optimizer_request = read(BATCH / "optimizer/request-01.json")
optimizer_data = json.loads(optimizer_request["Messages"][1]["Text"])
assert [o["taskId"] for o in optimizer_data["observations"]] == ["workspace-gates"]
for task in ("plan-readonly", "stream-sentinels"):
    assert task not in json.dumps(optimizer_request)
journal = read(STORE / "runs" / result["Result"]["RunId"] / "journal.json")
assert journal["stage"] == "finished" and len(journal["trials"]) == 4
assert journal["rounds"][0]["reason"] == "Invalid candidate: InvalidDataException"
assert result["Result"]["Candidate"] is None and result["Result"]["Outcome"] == 2
assert result["Active"]["Revision"] == 1 and result["Active"]["Version"] == result["Original"]
assert result["OldSessionPinned"] and result["NewSession"]["Version"] == result["Original"]
assert len(list((STORE / "versions/repository-repair").glob("*/bundle.json"))) == 1
assert not (ROOT / "artifacts/evolution-sdk/history/reserved-expanded-validation.claim.json").exists()
assert not list(STORE.rglob("*validation*"))
total = sum(t["Tokens"] for t in trials) + generation_tokens
assert total == result["Result"]["KnownTokens"] == 423132
print(json.dumps({"Schema": "real-auto-harness-audit.v1", "AssertionsPassed": True,
                  "Batch": str(BATCH.relative_to(ROOT)), "ResultHash": sha(BATCH / "result.json"),
                  "ControlsPassed": 24, "ToolChecksPassed": 46, "Trials": trials,
                  "GenerationRequests": generation_requests, "GenerationTokens": generation_tokens,
                  "TotalReportedTokens": total, "MonetaryCost": None,
                  "HeldoutUnused": True, "OriginalRetained": True,
                  "CandidateEvaluated": False, "RealImprovementProven": False,
                  "Limitation": "Raw candidate response and detailed validation exception were not persisted in this batch; exact rejection cause is unrecoverable from retained evidence."},
                 ensure_ascii=False, indent=2))
