"""Audit the one-shot real batch-v2 from retained artifacts; no provider calls."""
import hashlib
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
BASE = ROOT / "artifacts/auto-harness-real/batch-v2"


def read(p):
    return json.loads(p.read_text())


def sha(p):
    return hashlib.sha256(p.read_bytes()).hexdigest().upper()


def records(p):
    return [json.loads(l) for l in p.read_text().splitlines() if l.startswith("{")]


def usage(p):
    traces = list(p.glob("transport-*.json"))
    assert traces
    total = 0
    for f in traces:
        t = read(f)
        assert t["HttpStatus"] == 200 and t["HasTerminalSignal"]
        assert t["SentThinkingType"] == "disabled"
        u = t["UsageSnapshots"][-1]
        assert "input_tokens" in u and "output_tokens" in u
        total += sum(u.get(k, 0) for k in ("input_tokens", "output_tokens", "cache_read_input_tokens", "cache_creation_input_tokens"))
    return len(traces), total


def gate(old, new, gain):
    if not old and not new:
        return {"Passed": None, "Evaluated": False, "Reason": "Not executed; development gates did not qualify the candidate"}
    if not old or len(new) != len(old) or any(not t["result"]["completed"] for t in new):
        return {"Passed": False, "Reason": "Incomplete pairing"}
    preserved = True
    for a in old:
        b = next(t for t in new if t["taskId"] == a["taskId"])
        x, y = a["result"], b["result"]
        passed = {c["name"] for c in y["checks"] if c["passed"]}
        preserved &= all(c["name"] in passed for c in x["checks"] if c["passed"])
        preserved &= not x["passed"] or y["passed"]
        preserved &= y["metrics"]["quality"] >= x["metrics"]["quality"]
    def total(ts, key):
        return sum(t["result"]["metrics"]["usage"]["tokens"] if key == "tokens" else t["result"]["metrics"][key] for t in ts)
    qgain = (total(new, "quality") - total(old, "quality")) / len(old)
    timeratio = total(new, "elapsedSeconds") / total(old, "elapsedSeconds")
    tokenratio = total(new, "tokens") / total(old, "tokens")
    return {"Passed": preserved and qgain + 1e-12 >= gain and timeratio <= 1.5 and tokenratio <= 1.25,
            "ChecksAndTaskQualityPreserved": bool(preserved), "MeanQualityGain": qgain,
            "ElapsedRatio": timeratio, "TokenRatio": tokenratio}


claim = read(BASE / "batch-v2.claim.json")
BATCH = Path(claim["Directory"])
assert BATCH.parent == BASE and sha(BATCH / "plan.json") == claim["PlanHash"]
plan = read(BATCH / "plan.json")
result = read(BATCH / "result.json")
proof = read(BATCH / "candidate-compliance.json")
STORE = BASE / "bundles"
journal = read(STORE / "runs" / result["Result"]["RunId"] / "journal.json")
assert journal["stage"] == "finished"
controls = read(BATCH / "controls.json")
assert controls["Passed"] and len(controls["Controls"]) == 24 and len(controls["Tools"]) == 46
assert all(t["Passed"] for t in controls["Controls"] + controls["Tools"])
for file, expected in plan["SourceHashes"].items():
    assert sha(BATCH / "feedback-source" / file) == expected == sha(Path(plan["FeedbackSource"]) / file)
feedback = records(BATCH / "feedback-source/host-task-result.feedback")[0]
assert "HOST_AUTOMATED_ACCEPTANCE, NOT HUMAN RATING" in feedback["note"]
assert plan["WorkItem"]["Route"] == 4 and plan["WorkItem"]["Outcome"] == 0
session = records(BATCH / "feedback-source/repair/session.jsonl")
assert any(r["Sequence"] == feedback["seq"] and r["Kind"] == "ModelResponse" for r in session)
assert any(r["Kind"] == "RunFinished" and r["Payload"]["outcome"] == "Completed" for r in session)
prior = ROOT / "artifacts/auto-harness-real/20261210-013656-run-3317a519"
for file, expected in read(BATCH / "prior-development-hashes.json").items():
    assert sha(BATCH / "prior-development" / file) == expected == sha(prior / file)
assert result["Original"] == read(prior / "result.json")["Original"]
for file, key in (("Dougong.Evolution.Experiment.dll", "RunnerHash"), ("Dougong.Evolution.dll", "SdkHash"),
                  ("Dougong.Agent.dll", "AgentHash"), ("Dougong.Ai.dll", "AiHash")):
    assert sha(BATCH / "runner-source" / file) == plan[key]
assert sha(BATCH / "runner-source/catalog.json") == plan["CatalogHash"]
original = read(STORE / "versions/repository-repair" / proof["Original"]["ContentHash"] / "bundle.json")
candidate_path = STORE / "versions/repository-repair" / proof["Candidate"]["ContentHash"] / "bundle.json"
candidate = read(candidate_path)
assert sha(candidate_path) == proof["Candidate"]["ContentHash"]
assert [a for a in original["assets"] if a["kind"] != 1] == [a for a in candidate["assets"] if a["kind"] != 1]
delta = read(BATCH / "optimizer/response.txt")
parsed = read(BATCH / "optimizer/parsed-proposal.json")
assert set(delta) == {"method", "hypothesis", "sourceTaskIds"}
assert candidate["assets"][0]["content"] == delta["method"] == parsed["Bundle"]["Assets"][0]["Content"]
assert delta["sourceTaskIds"] == [o["TaskId"] for o in plan["PriorDevelopment"]]
gen_requests, gen_tokens = usage(BATCH / "optimizer")
assert gen_requests == 1 and gen_tokens == result["PreGenerationTokens"] == proof["PreGenerationTokens"]
assert journal["plan"]["maximumCampaignTokens"] + gen_tokens == 2_000_000
generation = read(BATCH / "optimizer/request-01.json")
catalog = {t["Id"]: t for t in read(BATCH / "runner-source/catalog.json")["Tasks"]}
for task in ("plan-readonly", "stream-sentinels"):
    assert task not in json.dumps(generation) and task not in delta["method"]
summary = []
tokens = gen_tokens
for trial in journal["trials"]:
    directory = BATCH / "trials" / trial["id"]
    assert (BATCH / "candidate-compliance.json").stat().st_mtime_ns < (directory / "request.json").stat().st_mtime_ns
    host = read(directory / "host-result.json")
    submission = read(directory / "submission.json")
    profile = read(directory / "model-profile.json")
    sealed = directory / "sealed-submission" / Path(catalog[trial["taskId"]]["TargetBefore"]["Path"]).name
    assert submission["SourceHash"] == sha(sealed) and submission["SubmissionDecision"]["Accepted"]
    assert submission["Outcome"] == "Submitted" and not submission["SkillLoaded"] and not host["NativeCompletedFabricated"]
    session = records(directory / "repair/session.jsonl")
    assert any(r["Kind"] == "ToolCallCompleted" and r["Payload"]["tool"] == "submit_source"
               and r["Payload"]["id"] == submission["SubmissionDecision"]["InvocationId"]
               and r["Payload"]["outcome"] == "Succeeded"
               and json.loads(r["Payload"]["content"])["sourceHash"] == sha(sealed) for r in session)
    requests, used = usage(directory / "repair")
    assert used == host["Result"]["Metrics"]["Usage"]["Tokens"] == trial["result"]["metrics"]["usage"]["tokens"]
    tokens += used
    assert profile["HarnessVersion"]["ContentHash"] == trial["version"]["contentHash"]
    assert profile["HarnessContext"] == {"ContextWindowTokens": 128000, "MaximumOutputTokens": 8192}
    assert profile["HarnessCompletion"]["RequiredChecks"] == ["compiled", "task"]
    assert profile["HarnessTools"]["AllowedToolIds"] == ["read_file", "search_source", "replace_lines", "replace_text", "build", "verify_examples", "apply_edits", "submit_source"]
    assert profile["Model"] == "mimo-v2.6-flash" and profile["ThinkingMode"] == "disabled"
    first = read(directory / "repair/request-01.json")
    system = first["Messages"][0]["Text"]
    assert hashlib.sha256(system.encode()).hexdigest().upper() == profile["SystemHash"]
    version = "original" if trial["version"]["contentHash"] == proof["Original"]["ContentHash"] else "candidate"
    assert (original if version == "original" else candidate)["assets"][0]["content"] in system
    for req in (directory / "repair").glob("request-*.json"):
        assert all(tool["Name"] != "skill" for tool in read(req)["Tools"])
    summary.append({"Task": trial["taskId"], "Version": version, "Passed": host["Result"]["Passed"],
                    "Completed": host["Result"]["Completed"], "Requests": requests, "Tokens": used,
                    "Seconds": host["Result"]["Metrics"]["ElapsedSeconds"],
                    "FailedChecks": [c["Name"] for c in host["Checks"] if not c["Passed"]]})
assert tokens == result["TotalReportedTokens"] == result["Result"]["KnownTokens"] + gen_tokens
assert len(summary) == result["Result"]["TaskExecutions"]
def select(split, version):
    return [t for t in journal["trials"] if catalog[t["taskId"]]["Split"] == split and
            (t["version"]["contentHash"] == proof["Original"]["ContentHash"]) == (version == "original")]
development = gate(select("development", "original"), select("development", "candidate"), .05)
validation = gate(select("validation", "original"), select("validation", "candidate"), 0)
reserved = ROOT / "artifacts/evolution-sdk/history/reserved-expanded-validation.claim.json"
if reserved.exists():
    assert read(reserved)["RunId"] == result["Result"]["RunId"] and development["Passed"]
else:
    assert not select("validation", "original") and not select("validation", "candidate")
assert result["OldSessionPinned"]
if result["Result"]["Outcome"] == 0:
    assert development["Passed"] and validation["Passed"] and result["Active"]["Revision"] == 2
    assert result["Active"]["Version"] == proof["Candidate"] == result["NewSession"]["Version"]
else:
    assert result["Active"]["Revision"] == 1 and result["Active"]["Version"] == result["Original"] == result["NewSession"]["Version"]
print(json.dumps({"Schema": "real-auto-harness-audit.v2", "AssertionsPassed": True,
                  "Batch": str(BATCH.relative_to(ROOT)), "ResultHash": sha(BATCH / "result.json"),
                  "Outcome": result["Result"]["Outcome"], "CandidateFrozenBeforeNewTrials": True,
                  "GenerationTokens": gen_tokens, "TotalReportedTokens": tokens, "MonetaryCost": None,
                  "Trials": summary, "DevelopmentGate": development, "ValidationGate": validation,
                  "HeldoutClaimed": reserved.exists(), "IsolatedPromotion": result["Result"]["Outcome"] == 0,
                  "OldSessionPinned": True, "NoProductionDeployment": True}, ensure_ascii=False, indent=2))
