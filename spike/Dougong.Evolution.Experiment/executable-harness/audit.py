"""Read-only audit. Recompute transport usage and verify immutable package/patch evidence.

Usage: python3 audit.py <real-batch-run-directory> <recovery-proof-directory> [...]
Prints JSON; never reruns a model, task or failed batch.
"""
import hashlib
import json
import sys
import zipfile
from pathlib import Path


def read(path):
    return json.loads(Path(path).read_text())


def sha(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest().upper()


def usage(directory):
    total, calls = 0, 0
    for path in Path(directory).rglob("transport-*.json"):
        row = read(path)
        assert row["HttpStatus"] == 200 and row["HasTerminalSignal"], str(path)
        final = row["UsageSnapshots"][-1]
        total += sum(final.get(k, 0) for k in (
            "input_tokens", "output_tokens", "cache_read_input_tokens", "cache_creation_input_tokens"))
        assert "input_tokens" in final and "output_tokens" in final, str(path)
        calls += 1
    return total, calls


def verify_package(directory, reference):
    path = Path(directory) / (reference["PackageHash"] + ".zip")
    assert sha(path) == reference["PackageHash"]
    with zipfile.ZipFile(path) as package:
        manifest = json.loads(package.read("manifest.json"))
        assert manifest["contract"] == reference["Contract"]
        assert set(package.namelist()) == {"manifest.json", *[f["path"] for f in manifest["files"]]}
        for item in manifest["files"]:
            assert hashlib.sha256(package.read(item["path"])).hexdigest().upper() == item["sha256"]


def real_batch(directory):
    directory = Path(directory)
    result = read(directory / "result.json")
    evaluation = result["Evaluation"]
    assert result["Stage"] == "NotDelivered" and result["Delivery"] is None
    assert evaluation["Outcome"] == 2 and evaluation["Rounds"] == 0 and evaluation["Candidate"] is None
    frozen = read(directory / "frozen.json")
    plan = frozen["Plan"]["Evaluation"]
    assert plan["Gates"]["MinimumDevelopmentQualityGain"] == 0.05
    assert plan["Gates"]["MaximumDurationRatio"] == 1.5
    assert plan["Gates"]["MaximumTokenRatio"] == 1.25
    development = {t["Id"] for t in plan["DevelopmentTasks"]}
    validation = {t["Id"] for t in plan["ValidationTasks"]}
    assert not development & validation
    observed, reported, attempts = set(), 0, 0
    for trial in (directory / "trials").iterdir():
        request = read(trial / "request.json")
        host = read(trial / "host-result.json")["Result"]
        assert host["Completed"] and host["Passed"] and all(c["Passed"] for c in host["Checks"])
        assert request["TaskId"] in development and request["TaskId"] not in observed
        assert request["Version"] == evaluation["Original"]
        raw, calls = usage(trial / "repair")
        assert raw == host["Metrics"]["Usage"]["Tokens"]
        observed.add(request["TaskId"])
        reported += raw
        attempts += calls
    assert observed == development and len(observed) == evaluation["TaskExecutions"] == 4
    assert reported == evaluation["KnownTokens"]
    active = read(directory / "bundles" / "active" / "repository-repair.json")
    assert active["revision"] == 1 and active["version"]["contentHash"] == evaluation["Original"]["ContentHash"]
    assert not list((directory / "bundles" / "evaluations").glob("*.json"))
    return {"scope": "fresh-real-task-baseline", "tasks": 4, "passed": 4,
            "http_requests": attempts, "tokens": reported, "candidate_evaluated": False, "promoted": False}


def recovery(directory):
    directory = Path(directory)
    result = read(directory / "result.json")
    generation_tokens, generation_calls = usage(directory / "generation")
    proposal = read(directory / "proposal.json")
    assert generation_calls == 1 and generation_tokens == proposal["Usage"]["Tokens"]
    if result["Stage"] == "PatchRejected":
        assert not result["Passed"] and not result["Promoted"]
        return {"scope": "recovery-integration", "passed": False, "stage": "PatchRejected",
                "generation_tokens": generation_tokens, "http_requests": generation_calls}
    assert result["Stage"] == "RealTruncationReplay" and result["Passed"]
    assert not result["Promoted"] and not result["ReservedTasksUsed"] and not result["OfficialDeliveryAccepted"]
    validation = result["Patch"]
    assert validation["Outcome"] == 0 and validation["ImprovementObserved"]
    assert sha(Path(validation["Directory"]) / "candidate.diff") == validation["PatchHash"]
    checks = {(c["Phase"], c["Name"]): c["ExitCode"] for c in validation["Checks"]}
    assert checks == {("baseline", "build"): 0, ("baseline", "regression"): 1,
                      ("candidate", "build"): 0, ("candidate", "regression"): 0}
    for phase in ("OriginalPackage", "CandidatePackage"):
        verify_package(directory / "packages", result[phase])
    decisions = read(directory / "decisions.json")
    assert not decisions["oldDecision"]["ContinueSubmission"] and decisions["newDecision"]["ContinueSubmission"]
    replay = read(directory / "live-handoff-replay" / "receipt.json")
    tokens, calls = usage(directory / "live-handoff-replay")
    assert calls == replay["NewActualProviderCalls"] and 1 <= calls <= 2
    assert tokens == replay["NewReportedTokens"] == result["ReplayTokens"] and tokens <= 5000
    assert replay["Decision"]["Accepted"] and replay["SourceUnchanged"]
    assert replay["TotalLogicalProviderCalls"] <= 12 and replay["OriginalElapsedPlusClosure"] <= 420
    return {"scope": "recovery-integration-only", "passed": True,
            "generation_tokens": generation_tokens, "replay_tokens": tokens,
            "http_requests": generation_calls + calls, "original_plus_closure_seconds": replay["OriginalElapsedPlusClosure"],
            "logical_requests": replay["TotalLogicalProviderCalls"], "promoted": False}


if __name__ == "__main__":
    print(json.dumps({"real_batch": real_batch(sys.argv[1]),
                      "recovery_proofs": {str(p): recovery(p) for p in sys.argv[2:]}}, indent=2))
