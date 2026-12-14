"""Freeze real stopped checkpoints without relabeling recovered truncations as failures.
No model/task execution. Both successful and failed attempts remain in the manifest.
"""
import argparse
import hashlib
import json
from pathlib import Path


def read(path):
    return json.loads(Path(path).read_text())


def digest(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest().upper()


def exact_usage(directory):
    paths = sorted(Path(directory).glob("transport-*.json"))
    total, calls = 0, len(paths)
    for path in paths:
        row = read(path)
        if row.get("HttpStatus") != 200 or not row.get("HasTerminalSignal") or not row.get("UsageSnapshots"):
            return None, calls
        last = row["UsageSnapshots"][-1]
        if not {"input_tokens", "output_tokens"} <= last.keys():
            return None, calls
        total += sum(last.get(k, 0) for k in ("input_tokens", "output_tokens", "cache_read_input_tokens", "cache_creation_input_tokens"))
    return (total if calls else None), calls


def classify(checkpoint, result, terminal, used_source, used_response, response_hash):
    """A failure is an observed terminal missing submission, not any max_tokens frame."""
    if checkpoint["Tokens"] is None or not terminal.get("HasTerminalSignal"):
        return "ineligible", "unknown-usage-or-terminal"
    if checkpoint["Submitted"]:
        if result["Completed"] and result["Passed"] and all(c["Passed"] for c in result["Checks"]):
            return "normal-protection", None
        return "other-observed-failure", "submitted-repair-did-not-pass"
    if checkpoint["TerminalReason"] != "max_tokens" or not checkpoint["NativeCompleted"]:
        return "other-observed-failure", "not-final-native-truncation"
    if checkpoint["RequestsUsed"] + checkpoint["ReviewCallsUsed"] >= checkpoint["MaximumRequests"] or checkpoint["MaximumSeconds"] - checkpoint["ElapsedSeconds"] < 10:
        return "ineligible", "original-continuation-budget-exhausted"
    if checkpoint["SourceHash"] in used_source or response_hash in used_response:
        return "ineligible", "candidate-generation-checkpoint-duplicate"
    return "independent-truncation-failure", None


def inventory(artifacts):
    rows = []
    for path in sorted(Path(artifacts).rglob("transport-*.json")):
        row = read(path)
        if row.get("StopReason") != "max_tokens":
            continue
        trial = path.parent.parent
        if not (trial / "request.json").exists() or not (trial / "submission.json").exists():
            category = "not-real-task-trial"
        else:
            submission = read(trial / "submission.json")
            accepted = (submission.get("SubmissionDecision") or {}).get("Accepted", False)
            category = "recovered-or-submitted" if accepted else "unsubmitted"
        rows.append({"path": str(path), "sha256": digest(path), "category": category})
    return rows


def verify_committed_receipt(trial, source_hash):
    submission = read(trial / "submission.json")
    decision = submission["SubmissionDecision"]
    assert decision["Accepted"] and decision["SourceHash"] == source_hash
    assert digest(trial / "handoff/source.cs") == source_hash
    invocation = decision["InvocationId"]
    declared, started, completed = None, None, None
    for line in (trial / "repair/session.jsonl").read_text().splitlines():
        if not line.startswith("{"):
            continue
        row = json.loads(line)
        payload = row.get("Payload")
        if not isinstance(payload, dict):
            continue
        if row.get("Kind") == "ModelResponse":
            calls = payload.get("calls", [])
            if any(c.get("id") == invocation for c in calls):
                assert len(calls) == 1 and calls[0]["tool"] == "submit_source"
                assert calls[0]["arguments"]["source_hash"] == source_hash
                declared = row["Sequence"]
        if payload.get("id") != invocation or payload.get("tool") != "submit_source":
            continue
        if row.get("Kind") == "ToolCallStarted":
            assert json.loads(payload["arguments"])["source_hash"] == source_hash
            started = row["Sequence"]
        if row.get("Kind") == "ToolCallCompleted":
            content = json.loads(payload["content"])
            assert payload["outcome"] == "Succeeded" and content["submitted"] and content["sourceHash"] == source_hash
            completed = row["Sequence"]
    assert declared is not None and started is not None and completed is not None and declared < started < completed


def freeze(directory):
    directory = Path(directory).resolve()
    plan = read(directory / "plan.json")
    collection = read(directory / "collection-result.json")
    for key in ("Original", "Candidate"):
        reference = plan[key]
        assert digest(directory / "packages" / (reference["PackageHash"] + ".zip")) == reference["PackageHash"]
    active = read(directory / "bundles/active/repository-repair.json")
    assert active["revision"] == 1
    assert not list((directory / "bundles/evaluations").glob("*.json"))
    results = read(directory / "acquisition-results.json")
    assert collection["Attempts"] == len(results) <= 8
    assert [r["Task"] for r in results] == plan["AcquisitionOrder"][:len(results)]
    repo = next(p for p in directory.parents if (p / "Dougong.slnx").exists())
    training = repo / "artifacts/auto-harness-executable/recovery-proof-2"
    evidence = read(training / "development-evidence.json")
    replay = read(training / "live-handoff-replay/receipt.json")
    used_source, used_response = {evidence["SourceHash"]}, {replay["RecordedResponseHash"]}
    samples, known, calls = [], 0, 0
    for acquisition in results:
        trial = directory / "trials" / acquisition["Trial"]
        capture = trial / "repair/stopped-checkpoint.json"
        source = trial / "repair/stopped-source.cs"
        tokens, count = exact_usage(trial / "repair")
        assert tokens == acquisition["Result"]["Metrics"]["Usage"]["Tokens"]
        calls += count
        if tokens is not None:
            known += tokens
        if not capture.exists():
            samples.append({"index": acquisition["Index"], "task": acquisition["Task"], "trial": acquisition["Trial"],
                            "category": "ineligible", "reason": "no-stopped-checkpoint", "tokens": tokens,
                            "files": {str(p.relative_to(directory)): digest(p) for p in sorted(trial.rglob("*.json"))}})
            continue
        checkpoint = read(capture)
        assert digest(source) == checkpoint["SourceHash"]
        profile = read(trial / "model-profile.json")
        assert profile["Model"] == "mimo-v2.6-flash" and profile["Protocol"] == 2 and profile["ThinkingMode"] == "disabled"
        assert profile["Seconds"] == 420 and profile["ModelCalls"] == 12 and profile["PublicVerifications"] == 2
        assert profile["HarnessContext"]["MaximumOutputTokens"] == 8192
        transport_paths = sorted((trial / "repair").glob("transport-*.json"))
        terminal = read(transport_paths[-1]) if transport_paths else {}
        assert tokens == checkpoint["Tokens"] == acquisition["Result"]["Metrics"]["Usage"]["Tokens"]
        responses = []
        for line in (trial / "repair/session.jsonl").read_text().splitlines():
            if not line.startswith("{"):
                continue
            row = json.loads(line)
            if row.get("Kind") == "ModelResponse":
                responses.append(row["Payload"].get("text") or "")
        response_hash = hashlib.sha256(responses[-1].encode()).hexdigest().upper() if responses else ""
        category, reason = classify(checkpoint, acquisition["Result"], terminal, used_source, used_response, response_hash)
        split = "development" if acquisition["Task"] in {"workspace-gates", "resource-base"} else "validation"
        if checkpoint["Submitted"]:
            verify_committed_receipt(trial, checkpoint["SourceHash"])
        files = [capture, source, trial / "request.json", trial / "submission.json", trial / "host-result.json",
                 trial / "model-profile.json", trial / "repair/session.jsonl", *transport_paths]
        samples.append({"index": acquisition["Index"], "task": acquisition["Task"], "trial": acquisition["Trial"],
                        "split": split, "category": category, "reason": reason, "sourceHash": checkpoint["SourceHash"],
                        "responseHash": response_hash, "tokens": tokens, "httpRequests": count,
                        "intermediateTruncations": sum(read(p).get("StopReason") == "max_tokens" for p in transport_paths[:-1]),
                        "files": {str(p.relative_to(directory)): digest(p) for p in files}})
    assert known == collection["KnownTokens"]
    counts = {split: {kind: sum(s.get("split") == split and s["category"] == kind for s in samples)
                      for kind in ("independent-truncation-failure", "normal-protection")}
              for split in ("development", "validation")}
    complete = collection["CompleteSchedule"] and known <= plan["MaximumCollectionTokens"]
    sufficient = complete and all(all(n >= 1 for n in count.values()) for count in counts.values())
    signatures = {split: {(s["task"], s["sourceHash"], s["responseHash"]) for s in samples
                         if s.get("split") == split and s["category"] == "independent-truncation-failure"}
                  for split in counts}
    assert not signatures["development"] & signatures["validation"]
    manifest = {"schema": "independent-truncation-samples.v1", "planHash": digest(directory / "plan.json"),
                "candidate": plan["Candidate"], "original": plan["Original"], "samples": samples, "counts": counts,
                "actualNewTokens": known, "httpRequests": calls, "sufficient": sufficient,
                "status": "FrozenReadyForPairedEvaluation" if sufficient else "FrozenInsufficientIndependentFailures" if complete else "FrozenIncompleteAcquisition",
                "reservedUsed": False, "candidateEvaluated": False, "promoted": False,
                "scope": "Fresh sessions of existing historical development tasks; task-family split of checkpoint samples. Original reserved acceptance remains untouched."}
    path = directory / "frozen-manifest.json"
    with path.open("x") as out:
        json.dump(manifest, out, indent=2)
    with (directory / "freeze-receipt.json").open("x") as out:
        json.dump({"manifestHash": digest(path), "status": manifest["status"], "counts": counts}, out, indent=2)
    return manifest


def verify(directory):
    directory = Path(directory).resolve()
    manifest = read(directory / "frozen-manifest.json")
    receipt = read(directory / "freeze-receipt.json")
    assert digest(directory / "frozen-manifest.json") == receipt["manifestHash"]
    assert digest(directory / "plan.json") == manifest["planHash"]
    total, calls = 0, 0
    for sample in manifest["samples"]:
        for relative, expected in sample["files"].items():
            assert digest(directory / relative) == expected, relative
        trial = directory / "trials" / sample["trial"]
        used, count = exact_usage(trial / "repair")
        assert used == sample["tokens"]
        total += used or 0
        calls += count
        checkpoint = read(trial / "repair/stopped-checkpoint.json") if (trial / "repair/stopped-checkpoint.json").exists() else None
        if checkpoint and checkpoint["Submitted"]:
            verify_committed_receipt(trial, checkpoint["SourceHash"])
    assert total == manifest["actualNewTokens"] and calls == manifest["httpRequests"]
    assert receipt["counts"] == manifest["counts"]
    for key, reference in (("Original", manifest["original"]), ("Candidate", manifest["candidate"])):
        assert digest(directory / "packages" / (reference["PackageHash"] + ".zip")) == reference["PackageHash"], key
    counts = {kind: sum(s["category"] == kind for s in manifest["samples"]) for kind in {s["category"] for s in manifest["samples"]}}
    assert not manifest["reservedUsed"] and not manifest["candidateEvaluated"] and not manifest["promoted"]
    assert read(directory / "bundles/active/repository-repair.json")["revision"] == 1
    return {"verified": True, "manifestHash": receipt["manifestHash"], "status": manifest["status"],
            "counts": counts, "splitCounts": manifest["counts"], "actualNewTokens": total,
            "httpRequests": calls, "reservedUsed": False, "candidateEvaluated": False, "promoted": False}


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("directory")
    parser.add_argument("--inventory", action="store_true")
    parser.add_argument("--verify", action="store_true")
    args = parser.parse_args()
    result = inventory(args.directory) if args.inventory else verify(args.directory) if args.verify else freeze(args.directory)
    print(json.dumps(result, indent=2))
