#!/usr/bin/env python3
"""Pin new historical scenarios and original reserved tasks. No models or mutations of old catalogs."""
import hashlib
import json
import subprocess
from pathlib import Path

repo = Path(__file__).resolve().parents[3]
root = repo / "spike/Dougong.Evolution.Experiment/corpus-live"

def git(*args):
    return subprocess.check_output(["git", *args], cwd=repo).decode()

def digest(data):
    return hashlib.sha256(data).hexdigest().upper()

def pin(revision, path):
    data = subprocess.check_output(["git", "show", revision + ":" + path], cwd=repo)
    return dict(Path=path, Blob=git("rev-parse", revision + ":" + path).strip(), Sha256=digest(data))

def files(revision, directory):
    return [p for p in git("ls-tree", "-r", "--name-only", revision, directory).splitlines() if p.endswith(".cs")]

specs = [
    ("http-empty", "54f982f", "src/Dougong.Ai/HttpClientChatClient.cs", "transport-validation",
     ["src/Dougong.Ai/ChatWireFormat.cs", "src/Dougong.Ai/ChatProtocol.cs", "src/Dougong.Ai/InvalidWireResponseException.cs"],
     "Reject HTTP-success bodies which are not valid SSE or contain undecodable payloads with InvalidWireResponseException. Preserve valid text aggregation, explicit empty terminal replies, original HTTP errors, usage and cancellation behavior. Do not retry or add model calls.",
     ["html-is-failure", "normal-text", "explicit-empty-terminal"], ["unrecognized-frames", "empty-body", "comment-only", "multi-frame-text", "status-preserved"],
     ["html-is-failure"], ["unrecognized-frames", "empty-body", "comment-only"]),
    ("failure-priority", "e9778d8", "src/Dougong.Ai/UsageFailureClassifier.cs", "failure-accounting",
     ["src/Dougong.Ai/UsageFailureKind.cs", "src/Dougong.Ai/InvalidWireResponseException.cs", "src/Dougong.Agent/ContextOverflowDetector.cs", "src/Dougong.Agent/ContextOverflowException.cs"],
     "Recognize typed and provider-reported context overflow before generic HTTP-status classification, including wrapped provider errors. Preserve ordinary HTTP authentication/rate/status, invalid-wire, cancellation and timeout classification. Cancellation messages alone must not trigger overflow.",
     ["typed-overflow", "http-overflow", "rate-limit-preserved"], ["nested-provider-overflow", "cancel-is-not-overflow", "timeout-preserved", "auth-preserved", "ordinary-bad-request", "invalid-wire-preserved"],
     ["typed-overflow", "http-overflow"], ["nested-provider-overflow"]),
    ("restored-results", "f466e5a", "src/Dougong.Agent/LoopAgentRuntime.cs", "restored-context",
     files("f466e5a", "src/Dougong.Agent"),
     "Apply the existing ToolResultLimits policy when rebuilding committed tool-result history for a new turn, as well as after live tool execution. Both text and FunctionResultContent sent to the model must be bounded, preserve call identity and tails, and leave committed input history unchanged. Preserve ordinary short results and tool exchanges.",
     ["restored-large-result", "small-result-preserved"], ["three-large-results", "exact-limit-preserved", "unkeyed-tool-result", "one-over-limit"],
     ["restored-large-result"], ["three-large-results", "unkeyed-tool-result", "one-over-limit"]),
    ("activation-budget", "ec59191", "src/Dougong.Kernel/DougongKernel.cs", "plugin-activation",
     files("ec59191", "src/Dougong.Kernel"),
     "Enforce the configured activation deadline even when plugin activation blocks synchronously before its first await and ignores cancellation. Isolate the timed-out generation, reject its reactivation, and keep other plugins activatable. Preserve asynchronous timeout, normal activation, cancellation and activation-scope semantics. Do not raise or remove the activation timeout.",
     ["sync-activation-budget", "ordinary-activation"], ["sync-generation-isolated", "other-plugin-still-activates", "isolated-cannot-reactivate", "async-timeout-preserved"],
     ["sync-activation-budget"], ["sync-generation-isolated", "isolated-cannot-reactivate"]),
]
tasks = []
for name, revision, target, family, support, contract, public, acceptance, before_public, before_acceptance in specs:
    after = git("rev-parse", revision).strip()
    before = git("rev-parse", revision + "^").strip()
    driver = root / "drivers" / (name + ".cs.txt")
    tasks.append(dict(Id=name, Split="development", Family=family, IndependenceGroup=after,
                      Before=before, After=after, TargetBefore=pin(before, target), TargetAfter=pin(after, target),
                      SupportRevision=after, SupportFiles=[pin(after, p) for p in support if p != target],
                      Contract=contract, Driver="drivers/" + driver.name, DriverSha256=digest(driver.read_bytes()),
                      Packages={"Microsoft.Extensions.AI.Abstractions": "10.11.0"} if name != "activation-budget" else {},
                      Cases=dict(public=public, acceptance=acceptance), ExpectedBeforeFailures=dict(public=before_public, acceptance=before_acceptance)))
old = json.loads((repo / "spike/Dougong.Evolution.Experiment/corpus-next/catalog.json").read_text())
for task in old["Tasks"]:
    if task["Split"] == "validation":
        task = dict(task)
        task["Driver"] = "../corpus-next/" + task["Driver"]
        tasks.append(task)
catalog = dict(Schema="historical-live-diversity.v1", Tasks=tasks,
               AcquisitionOrder=[s[0] for s in specs],
               CapturePartitions={s[0]: "Development" if i < 2 else "Validation" for i, s in enumerate(specs)},
               Selection="Four distinct historical fixes and target files. One acquisition each; no repeated old acquisition task or budget reduction. Original reserved tasks are unchanged and not acquisition inputs.")
encoded = (json.dumps(catalog, indent=2, ensure_ascii=False) + "\n").encode()
(root / "catalog.json").write_bytes(encoded)
print(digest(encoded))
