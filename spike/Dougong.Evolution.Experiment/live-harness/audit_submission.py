#!/usr/bin/env python3
"""Read existing live submission evidence; never call providers or reexecute tasks."""
import argparse
import hashlib
import json
import re
import sys
from pathlib import Path

repo = Path(__file__).resolve().parents[3]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--batch", choices=["submission-batch-1", "submission-batch-2"], default="submission-batch-1")
parser.add_argument("--write", action="store_true")
options = parser.parse_args()
root = repo / "artifacts/auto-harness-live" / options.batch
read = lambda p: json.loads(p.read_text())
manifest = root / "pre-requalification-hashes.json"
if not manifest.exists():
    manifest = root / "original-evidence-hashes.json"
    if not manifest.exists():
        files = [root / "plan.json", root / "result.json", root / "acquisition-results.json"]
        for pattern in ["capture/*/observations/*.json", "acquisition/trials/*/repair/session.jsonl", "acquisition/trials/*/repair/transport-*.json", "acquisition/trials/*/repair/stopped-source.cs", "acquisition/trials/*/host-result.json"]:
            files.extend(root.glob(pattern))
        if not options.write:
            raise SystemExit("Freeze original evidence hashes once with --write after the collection has completed")
        with manifest.open("x") as stream:
            json.dump({str(p.relative_to(repo)): hashlib.sha256(p.read_bytes()).hexdigest().upper() for p in files}, stream, indent=2)
original_hashes = read(manifest)
for relative, expected in original_hashes.items():
    assert hashlib.sha256((repo / relative).read_bytes()).hexdigest().upper() == expected, relative
results = read(root / "acquisition-results.json")
tokens = 0
requests = 0
natural_terminal_failures = 0
rows = []
for entry in results:
    trial = root / "acquisition/trials" / entry["Trial"]
    stopped_path = trial / "repair/stopped-checkpoint.json"
    stopped = read(stopped_path) if stopped_path.exists() else {}
    receipts = read(trial / "submission.json")
    native = receipts["NativeOutcome"]
    requests += len(list((trial / "repair").glob("transport-*.json")))
    reported = entry["Result"]["Metrics"]["Usage"]["Tokens"]
    if reported is not None:
        tokens += reported
    final = stopped.get("TerminalReason")
    submitted = stopped.get("Submitted", bool(receipts.get("SubmissionDecision", {}) and receipts["SubmissionDecision"]["Accepted"]))
    if final == "max_tokens" and not submitted:
        natural_terminal_failures += 1
    rows.append(dict(task=entry["Task"], trial=entry["Trial"], submitted=submitted,
                     passed=entry["Result"]["Passed"], nativeOutcome=native,
                     terminalReason=final, tokens=entry["Result"]["Metrics"]["Usage"]["Tokens"]))
audits = []
for p in (root / "proofs").glob("*.audit.json"):
    corrected = p.with_name(p.name.replace(".audit.json", ".audit-v2.json"))
    audits.append(read(corrected if corrected.exists() else p))
policy_id = read(root / "plan.json")["Policy"]["Id"]
status = read(root / "capture" / policy_id / "status.json")
budget = read(root / "budget.json")
assert budget["KnownTokens"] >= tokens
if not (root / "paired").exists():
    assert tokens == budget["KnownTokens"]
credential_files = []
for p in root.rglob("*"):
    if p.is_file() and p.suffix in {".json", ".jsonl", ".log", ".cs", ".md"}:
        if re.search(rb"tp-[a-z0-9]{32,}", p.read_bytes()):
            credential_files.append(str(p.relative_to(repo)))
assert not credential_files
report = dict(attempts=len(results), submitted=sum(r["submitted"] for r in rows),
              passed=sum(r["passed"] for r in rows), behavioralFailures=sum(r["submitted"] and not r["passed"] for r in rows),
              knownTokens=tokens, sharedBudgetKnownTokens=budget["KnownTokens"], unknownUsage=budget["UnknownUsage"], actualHttpRequests=requests, naturalTerminalSubmissionFailures=natural_terminal_failures,
              verifiedPersistentSubmissionProofs=sum(a["VerifiedSubmissionStore"] and a["ExactProviderUsage"] for a in audits), qualified=status["qualified"], counts=status["counts"],
              originalEvidenceFilesUnchanged=len(original_hashes), credentialPatternFiles=credential_files,
              paired=(root / "capture" / policy_id / "evaluation.claim").exists(), reservedUsed=(repo / "artifacts/evolution-sdk/history/reserved-expanded-validation.claim.json").exists(),
              delivered=(root / "delivery").exists(), activeRevision=read(root / "bundles/active/repository-repair.json")["revision"],
              observationsReplayed=False, campaignOutcome=read(root / "capture" / policy_id / "result.json")["stage"] if (root / "capture" / policy_id / "result.json").exists() else status["waiting"]["stage"], rows=rows)
if options.batch == "submission-batch-2":
    catalog_bytes = (root / "runner-source/catalog.json").read_bytes()
    assert hashlib.sha256(catalog_bytes).hexdigest().upper() == read(root / "plan.json")["CatalogHash"]
    catalog = json.loads(catalog_bytes)
    acquired = [t for t in catalog["Tasks"] if t["Split"] == "development"]
    assert len({t["After"] for t in acquired}) == 4
    assert len({t["TargetBefore"]["Path"] for t in acquired}) == 4
    assert [r["task"] for r in rows] == catalog["AcquisitionOrder"][:len(rows)]
    assert all(c["Valid"] for c in read(root / "controls.json"))
    report["historicalControlGroups"] = len(read(root / "controls.json"))
    report["independentScenarios"] = [{"task": t["Id"], "commit": t["After"], "target": t["TargetBefore"]["Path"]} for t in acquired]
output = json.dumps(report, indent=2, ensure_ascii=False)
if options.write:
    (root / "audit.json").write_text(output + "\n")
print(output)
