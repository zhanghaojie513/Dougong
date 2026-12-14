"""Read-only audit of real structural batch-v7. Never runs models or task code."""
import hashlib
import json
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
BASE = ROOT / "artifacts/auto-harness-real/batch-v7"
PROFILE = "tools-source-validation-contract-v3"


def read(p):
    return json.loads(p.read_text())


def sha(p):
    return hashlib.sha256(p.read_bytes()).hexdigest().upper()


def records(p):
    return [json.loads(l) for l in p.read_text().splitlines() if l.startswith("{")]


def usage(p):
    files = list(p.rglob("transport-*.json"))
    assert files
    total = 0
    for f in files:
        d = read(f)
        assert d["HttpStatus"] == 200 and d["HasTerminalSignal"] and d["SentThinkingType"] == "disabled"
        u = d["UsageSnapshots"][-1]
        assert "input_tokens" in u and "output_tokens" in u
        total += sum(u.get(k, 0) for k in ("input_tokens", "output_tokens", "cache_read_input_tokens", "cache_creation_input_tokens"))
    return len(files), total


def gate(old, new, gain):
    if not old and not new:
        return {"Passed": None, "Evaluated": False}
    if not old or len(old) != len(new) or any(not t["result"]["completed"] for t in old + new):
        return {"Passed": False, "Reason": "Incomplete pairing"}
    preserved = True
    for a in old:
        x = a["result"]
        y = next(t for t in new if t["taskId"] == a["taskId"])["result"]
        passed = {c["name"] for c in y["checks"] if c["passed"]}
        preserved &= all(c["name"] in passed for c in x["checks"] if c["passed"])
        preserved &= not x["passed"] or y["passed"]
        preserved &= y["metrics"]["quality"] >= x["metrics"]["quality"]
    def total(ts, key):
        return sum(t["result"]["metrics"]["usage"]["tokens"] if key == "tokens" else t["result"]["metrics"][key] for t in ts)
    quality = (total(new, "quality") - total(old, "quality")) / len(old)
    elapsed = total(new, "elapsedSeconds") / total(old, "elapsedSeconds")
    tokens = total(new, "tokens") / total(old, "tokens")
    return {"Passed": bool(preserved and quality + 1e-12 >= gain and elapsed <= 1.5 and tokens <= 1.25),
            "ChecksAndQualityPreserved": bool(preserved), "MeanQualityGain": quality, "ElapsedRatio": elapsed, "TokenRatio": tokens}


claim = read(BASE / "batch-v7.claim.json")
BATCH = Path(claim["Directory"])
assert BATCH.parent == BASE and claim["PlanHash"] == sha(BATCH / "plan.json")
plan = read(BATCH / "plan.json")
result = read(BATCH / "result.json")
proof = read(BATCH / "candidate-compliance.json")
STORE = BASE / "bundles"
journal = read(STORE / "runs" / result["Result"]["RunId"] / "journal.json")
assert journal["stage"] == "finished"
controls = read(BATCH / "controls.json")
assert controls["Passed"] and len(controls["Controls"]) == 24 and len(controls["Tools"]) == 91
assert all(c["Passed"] for c in controls["Controls"] + controls["Tools"])
for file, expected in plan["SourceHashes"].items():
    assert sha(BATCH / "feedback-source" / file) == expected == sha(Path(plan["FeedbackSource"]) / file)
feedback = records(BATCH / "feedback-source/host-task-result.feedback")[0]
assert "HOST_AUTOMATED_ACCEPTANCE, NOT HUMAN RATING" in feedback["note"]
assert plan["WorkItem"]["Route"] == 4
source_records = records(BATCH / "feedback-source/repair/session.jsonl")
assert any(r["Sequence"] == feedback["seq"] and r["Kind"] == "ModelResponse" for r in source_records)
assert any(r["Kind"] == "RunFinished" and r["Payload"]["outcome"] == "Completed" for r in source_records)
prior = ROOT / "artifacts/auto-harness-real/batch-v4/20261210-070824-run-2e882fef"
for file, expected in read(BATCH / "prior-development-hashes.json").items():
    assert sha(BATCH / "prior-development" / file) == expected == sha(prior / file)
assert len(plan["PriorDevelopment"]) == 8 and sum(o["Passed"] for o in plan["PriorDevelopment"]) == 5
for name, key in (("Dougong.Evolution.Experiment.dll", "RunnerHash"), ("Dougong.Evolution.dll", "SdkHash"), ("Dougong.Agent.dll", "AgentHash"), ("Dougong.Ai.dll", "AiHash")):
    assert sha(BATCH / "runner-source" / name) == plan[key]
assert sha(BATCH / "runner-source/catalog.json") == plan["CatalogHash"]
catalog = {t["Id"]: t for t in read(BATCH / "runner-source/catalog.json")["Tasks"]}
task_prompts = {t["Id"]: t["Prompt"] for t in plan["Plan"]["DevelopmentTasks"] + plan["Plan"]["ValidationTasks"]}
versions = {}
for label, key in (("original", "Original"), ("candidate", "Candidate")):
    path = STORE / "versions/repository-repair" / proof[key]["ContentHash"] / "bundle.json"
    assert sha(path) == proof[key]["ContentHash"] and path.stat().st_size == proof[key]["ByteLength"]
    versions[label] = read(path)
def asset(label, kind):
    return next(a for a in versions[label]["assets"] if a["kind"] == kind)
assert asset("original", 1) == asset("candidate", 1) and asset("original", 2) == asset("candidate", 2)
assert asset("original", 3)["content"] == asset("candidate", 3)["content"]
assert asset("original", 3)["target"] == "tools" and asset("candidate", 3)["target"] == PROFILE
assert json.loads(asset("original", 4)["content"])["RequiredChecks"] == ["compiled", "task"]
assert json.loads(asset("candidate", 4)["content"])["RequiredChecks"] == ["compiled", "task", "current-source-evidence", "contract-review-policy"]
assert all(a["kind"] != 0 for v in versions.values() for a in v["assets"])
choice = read(BATCH / "seed-proposal/optimizer/response.txt")
assert set(choice) == {"executionProfile", "hypothesis", "failedEvidenceIds", "protectedSuccessEvidenceIds"} and choice["executionProfile"] == "source-validation-contract-v3"
assert choice["hypothesis"] == proof["Hypothesis"]
inventory = read(BATCH / "seed-proposal/optimizer/evidence-inventory.json")
assert len(inventory) == 8 and len({e["Id"] for e in inventory}) == 8
assert sum(e["Passed"] for e in inventory) == 5
for entry in inventory:
    assert sha(Path(entry["SourcePath"])) == entry["SourceSha256"]
    host_source = read(Path(entry["SourcePath"]))["Result"]
    assert host_source["Passed"] == entry["Passed"] == all(c["Passed"] for c in entry["Checks"])
    assert entry["Id"].startswith("S-" if entry["Passed"] else "F-")
failed_ids = choice["failedEvidenceIds"]
protected_ids = choice["protectedSuccessEvidenceIds"]
assert failed_ids and len(set(failed_ids)) == len(failed_ids) and all(any(e["Id"] == i and not e["Passed"] for e in inventory) for i in failed_ids)
assert len(set(protected_ids)) == len(protected_ids) and set(protected_ids) == {e["Id"] for e in inventory if e["Passed"]}
bindings = read(BATCH / "seed-proposal/optimizer/evidence-bindings.json")
assert {e["Id"] for e in bindings["FailedEvidence"]} == set(failed_ids)
assert {e["Id"] for e in bindings["ProtectedSuccessEvidence"]} == set(protected_ids)
assert not bindings["SuccessReferencesUsedAsFailures"]
assert set(bindings["SdkFailureTaskIds"]) == {e["TaskId"] for e in inventory if e["Id"] in failed_ids}
assert set(proof["SourceTaskIds"]) == set(bindings["SdkFailureTaskIds"])
proposal_input = json.loads(read(BATCH / "seed-proposal/optimizer/request-01.json")["Messages"][1]["Text"])
assert {e["id"] for e in proposal_input["failedEvidence"]} == {e["Id"] for e in inventory if not e["Passed"]}
assert {e["id"] for e in proposal_input["successProtectionEvidence"]} == {e["Id"] for e in inventory if e["Passed"]}
assert all(e["actualOutcome"] == "Passed" and e["noObservedFailures"] and "failureFeedback" not in e for e in proposal_input["successProtectionEvidence"])
replay_path = BATCH / "optimizer/replay-grounding.json"
if replay_path.exists():
    replay = read(replay_path)
    assert replay["AssetsUnchanged"] and replay["NoSuccessEvidenceConvertedToFailure"]
    assert set(replay["SdkFailureTaskIds"]) == set(replay["OriginalFailureTaskIds"]) & set(replay["NewBaselineFailedTaskIds"])
    assert set(replay["OriginalFailureTaskIds"]) == set(bindings["SdkFailureTaskIds"])

calls, gen_tokens = 0, 0
assert not list((BATCH / "optimizer").rglob("transport-*.json"))
assert calls == 0 and gen_tokens == result["PreGenerationTokens"]
assert journal["plan"]["maximumCampaignTokens"] + gen_tokens + result["HandoffReplayTokens"] == 2_000_000
generation = read(BATCH / "seed-proposal/optimizer/request-01.json")
assert all(t not in json.dumps(generation) for t in ("plan-readonly", "stream-sentinels"))
seed = read(BATCH / "seed-provenance.json")
assert seed["NewGenerationCalls"] == 0 and seed["NewGenerationTokens"] == 0 and seed["HistoricalGenerationTokens"] == 15295
for file, expected in seed["SourceHashes"].items():
    assert sha(BATCH / "seed-proposal" / file) == expected == sha(Path(seed["Source"]) / file)
assert proof["Candidate"] == read(BATCH / "seed-proposal/candidate-compliance.json")["Candidate"]
live_dir = BATCH / "live-handoff-replay"
live = read(live_dir / "receipt.json")
assert live["RecordedResponseReplayed"] and live["Decision"]["Accepted"] and live["SourceUnchanged"]
live_calls, live_tokens = usage(live_dir)
assert 1 <= live_calls <= 2 and live_calls == live["NewActualProviderCalls"]
assert live_tokens == live["NewReportedTokens"] == result["HandoffReplayTokens"]
assert live["TotalLogicalProviderCalls"] == live["OriginalProviderCalls"] + live_calls <= 12
assert live["OriginalElapsedPlusClosure"] <= 420 and live["ElapsedSeconds"] <= live["TransferredRemainingSeconds"]
assert sha(live_dir / "handoff/source.cs") == read(Path(live["Source"]) / "submission.json")["SourceHash"]
for request_file in sorted(live_dir.glob("request-*.json"))[1:]:
    request = read(request_file)
    assert [t["Name"] for t in request["Tools"]] == ["submit_source"] and request["MaxOutputTokens"] == 256
tokens = gen_tokens + result["HandoffReplayTokens"]
summary = []
for trial in journal["trials"]:
    directory = BATCH / "trials" / trial["id"]
    assert (BATCH / "candidate-compliance.json").stat().st_mtime_ns < (directory / "request.json").stat().st_mtime_ns
    host = read(directory / "host-result.json")
    sub = read(directory / "submission.json")
    session = records(directory / "repair/session.jsonl")
    profile = read(directory / "model-profile.json")
    execution = read(directory / "tool-execution-policy.json")
    report = read(directory / "report.json")
    version = "original" if trial["version"]["contentHash"] == proof["Original"]["ContentHash"] else "candidate"
    assert profile["HarnessVersion"]["ContentHash"] == trial["version"]["contentHash"]
    assert execution["SourceValidationRequired"] == (version == "candidate") == sub["SourceValidationRequired"]
    assert execution["ContractAuditRequired"] == (version == "candidate") == sub["ContractAuditRequired"]
    assert execution["CompactContractReview"] == (version == "candidate")
    assert execution["ReliableHandoff"] == "bounded-submit-continuation-v1" and sub["ReliableHandoff"]
    assert sub["ClosureAttempts"] <= 2
    assert execution["Profile"] == (PROFILE if version == "candidate" else "tools")
    assert execution["BoundToHarness"] == profile["HarnessVersion"]
    assert profile["HarnessContext"] == {"ContextWindowTokens": 128000, "MaximumOutputTokens": 8192}
    assert profile["Model"] == "mimo-v2.6-flash" and profile["ThinkingMode"] == "disabled"
    assert profile["HarnessTools"]["AllowedToolIds"] == json.loads(asset(version, 3)["content"])["AllowedToolIds"]
    assert profile["HarnessCompletion"]["RequiredChecks"] == json.loads(asset(version, 4)["content"])["RequiredChecks"]
    n, used = usage(directory / "repair")
    main_calls = len(list((directory / "repair").glob("request-*.json")))
    review_calls = sub["ContractReviewCalls"]
    assert n == main_calls + review_calls <= 12 and review_calls <= 2
    assert used == host["Result"]["Metrics"]["Usage"]["Tokens"]
    tokens += used
    first = read(directory / "repair/request-01.json")
    system = first["Messages"][0]["Text"]
    assert hashlib.sha256(system.encode()).hexdigest().upper() == profile["SystemHash"] and asset(version, 1)["content"] in system
    for start_file in (directory / "repair").glob("closure-*-start.json"):
        start = read(start_file)
        assert start["Policy"] == "bounded-submit-continuation-v1" and start["MaximumTotalProviderCalls"] == 12
        assert start["MaximumClosureAttempts"] == 2 and start["NoSourceEdits"] and start["RemainingSeconds"] > 0
        next_call = start["RepairCallsUsed"] + 1
        request = read(directory / "repair" / ("request-%02d.json" % next_call))
        assert [t["Name"] for t in request["Tools"]] == ["submit_source"] and request["MaxOutputTokens"] == 256
        assert "HOST SUBMISSION-ONLY CONTINUATION" in request["Messages"][-2]["Text"]
        end = read(start_file.with_name(start_file.name.replace("-start", "-result")))
        assert end["SourceUnchanged"] and end["RepairCallsUsed"] == next_call
        assert end["RepairCallsUsed"] + end["ReviewCallsUsed"] <= 12 and end["ElapsedSeconds"] <= 420
    if host["Result"]["Completed"]:
        sealed = directory / "sealed-submission" / Path(catalog[trial["taskId"]]["TargetBefore"]["Path"]).name
        assert sha(sealed) == sub["SourceHash"] and sub["Outcome"] == "Submitted" and sub["SubmissionDecision"]["Accepted"]
        assert any(r["Kind"] == "ToolCallCompleted" and r["Payload"]["tool"] == "submit_source"
                   and r["Payload"]["id"] == sub["SubmissionDecision"]["InvocationId"] and r["Payload"]["outcome"] == "Succeeded"
                   and json.loads(r["Payload"]["content"])["sourceHash"] == sha(sealed) for r in session)
    assert not host["NativeCompletedFabricated"] and not sub["SkillLoaded"]
    receipts = records(directory / "repair/source-validation.jsonl") if version == "candidate" and (directory / "repair/source-validation.jsonl").exists() else []
    forced = 0
    if version == "candidate":
        assert len(receipts) <= report["Verifications"] <= 2 and [r["Verification"] for r in receipts] == sorted(r["Verification"] for r in receipts)
        for r in receipts:
            assert r["Checks"] and r["PublicPassed"] == all(c["Passed"] for c in r["Checks"])
            assert r["Compiled"] == (not any(c["Name"] == "build" and not c["Passed"] for c in r["Checks"]))
            if r["EvidenceOutcome"] == "ProgramTimedOut":
                assert not r["CheckCompleted"] and not r["PublicPassed"]
                assert any(c["Name"] == "execution" and "process-timeout" in c["Actual"] for c in r["Checks"])
            else:
                assert r["CheckCompleted"]
        if host["Result"]["Completed"]:
            assert sub["SourceValidation"] == receipts[-1] and sub["SourceValidation"]["SourceHash"] == sub["SourceHash"]
            assert any(c["Name"] == "current-source-evidence" and c["Passed"] for c in host["Result"]["Checks"])
        for request_path in (directory / "repair").glob("request-*.json"):
            request = read(request_path)
            index = int(request_path.stem.split("-")[-1])
            hint = request["Messages"][-1]["Text"]
            hash_match = re.search(r"Current source_hash: ([A-F0-9]{64})", hint)
            assert hash_match
            prior_receipts = [r for r in receipts if r["Request"] < index]
            current = prior_receipts[-1] if prior_receipts else None
            if 8 <= index < 11 and "SUBMISSION PHASE:" not in hint and len(prior_receipts) < 2 and (current is None or current["SourceHash"] != hash_match.group(1)):
                assert [t["Name"] for t in request["Tools"]] == ["verify_examples"] and request["MaxOutputTokens"] == 256
                forced += 1
        review_receipts = records(directory / "repair/contract-review-receipts.jsonl") if (directory / "repair/contract-review-receipts.jsonl").exists() else []
        assert len(review_receipts) == review_calls
        for review in review_receipts:
            review_dir = directory / "repair/contract-reviews" / ("review-%02d" % review["Call"])
            assert read(review_dir / "receipt.json") == review
            r = read(review_dir / "request-01.json")
            assert len(r["Messages"]) == 2 and r["Tools"] == [] and r["MaxOutputTokens"] == 2048
            data = json.loads(r["Messages"][1]["Text"])
            contract = catalog[trial["taskId"]]["Contract"]
            assert data["Contract"] == contract
            assert data["ContractHash"] == review["ContractHash"] == hashlib.sha256(contract.encode()).hexdigest().upper()
            source = "\n".join(row["Text"] for row in data["Source"])
            assert list(range(1, len(data["Source"]) + 1)) == [row["Line"] for row in data["Source"]]
            assert hashlib.sha256(source.encode()).hexdigest().upper() == review["SourceHash"] == data["SourceHash"]
            assert all(task not in json.dumps(data) for task in ("plan-readonly", "stream-sentinels")) if catalog[trial["taskId"]]["Split"] == "development" else True
            if review["Completed"]:
                payload = read(review_dir / "response.txt")
                normalization = read(review_dir / "normalization.json")
                normalized_ids = [o["id"] for o in payload["obligations"] if o["status"] in ("gap", "uncertain") and o.get("evidence") is None]
                assert normalization["MissingNegativeEvidenceNormalizedToEmpty"] == normalized_ids and normalization["CoveredClaimsUnchanged"]
                for o in payload["obligations"]:
                    if o["id"] in normalized_ids:
                        o["evidence"] = []
                assert payload["obligations"] == [{"id": o["Id"], "status": o["Status"], "reason": o["Reason"],
                                                    "evidence": [{"startLine": e["StartLine"], "endLine": e["EndLine"], "quote": e["Quote"]} for e in o["Evidence"]]} for o in review["Obligations"]]
                assert sorted(o["id"] for o in payload["obligations"]) == sorted(o["Id"] for o in data["Obligations"])
                lines = source.split("\n")
                for row in payload["obligations"]:
                    assert row["status"] in ("covered", "gap", "uncertain") and row["reason"]
                    assert row["evidence"] or row["status"] != "covered"
                    for span in row["evidence"]:
                        assert 1 <= span["startLine"] <= span["endLine"] <= len(lines)
                        assert span["quote"] and span["quote"] in "\n".join(lines[span["startLine"] - 1:span["endLine"]])
        if host["Result"]["Passed"]:
            assert sub["ContractReview"]["SourceHash"] == sub["SourceHash"] and sub["ContractReview"]["ContractHash"] == hashlib.sha256(catalog[trial["taskId"]]["Contract"].encode()).hexdigest().upper()
            assert any(c["Name"] == "contract-review-policy" and c["Passed"] for c in host["Result"]["Checks"])
    else:
        review_receipts = []
        assert review_calls == 0
    failed_handoff = (directory / "failed-attempt.json").exists()
    if failed_handoff:
        failure = read(directory / "failed-attempt.json")
        assert failure["Disposition"] == "FailedAttempt.ProgramTimedOut" and failure["SourceHash"] == sub["SourceHash"] and not failure["SuccessEligible"]
        assert host["Result"]["Completed"] and not host["Result"]["Passed"] and host["Result"]["Metrics"]["Quality"] == 0
    summary.append({"Task": trial["taskId"], "Version": version, "Completed": host["Result"]["Completed"], "Passed": host["Result"]["Passed"],
                    "Tokens": used, "Requests": n, "Seconds": host["Result"]["Metrics"]["ElapsedSeconds"],
                    "AttemptedPublicRuns": report["Verifications"], "ValidationEvidenceReceipts": len(receipts) if version == "candidate" else None,
                    "CompletedCheckReceipts": sum(r["CheckCompleted"] for r in receipts) if version == "candidate" else None,
                    "TimedOutCheckReceipts": sum(r["EvidenceOutcome"] == "ProgramTimedOut" for r in receipts),
                    "MainModelCalls": main_calls, "ContractReviewCalls": review_calls,
                    "ClosureAttempts": sub["ClosureAttempts"],
                    "ReviewCompleted": sum(r["Completed"] for r in review_receipts), "ReviewsWithGaps": sum(r["Completed"] and r["HasGaps"] for r in review_receipts),
                    "FailedTimeoutHandoff": failed_handoff,
                    "ForcedVerificationRequests": forced, "ReceiptMatchesSubmittedBytes": bool(receipts and receipts[-1]["SourceHash"] == sub["SourceHash"]),
                    "FailedChecks": [c["Name"] for c in host["Checks"] if not c["Passed"]]})
assert tokens == result["TotalReportedTokens"] == result["Result"]["KnownTokens"] + gen_tokens + result["HandoffReplayTokens"]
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
    assert result["Active"]["Version"] == proof["Candidate"] == result["NewSession"]["Version"] and result["NewSessionExecutionProfile"] == PROFILE
else:
    assert result["Active"]["Revision"] == 1 and result["Active"]["Version"] == result["Original"] == result["NewSession"]["Version"]
    assert result["NewSessionExecutionProfile"] == "tools"
print(json.dumps({"Schema": "real-auto-harness-audit.v7", "AssertionsPassed": True, "Batch": str(BATCH.relative_to(ROOT)),
                  "ResultHash": sha(BATCH / "result.json"), "Outcome": result["Result"]["Outcome"], "SystemPromptUnchanged": True,
                  "HistoricalControls": 24, "ToolControls": 91, "TotalReportedTokens": tokens, "GenerationTokens": gen_tokens, "LiveHandoffReplayTokens": live_tokens, "MonetaryCost": None,
                  "Trials": summary, "DevelopmentGate": development, "ValidationGate": validation, "HeldoutClaimed": reserved.exists(),
                  "IsolatedPromotion": result["Result"]["Outcome"] == 0, "HostExecutionAdapterRequired": True, "NoProductionDeployment": True}, ensure_ascii=False, indent=2))
