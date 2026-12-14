"""Summarize public tool traces and sealed outcomes; never calls a model.

Usage: python3 summarize_history_workflow.py RUN_DIR [RUN_DIR ...] --output FILE
"""
import argparse
import collections
import hashlib
import json
from pathlib import Path


def read(path):
    return json.loads(path.read_text())


def summarize(directory):
    manifest = read(directory / "manifest.json")
    profile = read(directory / "model-profile.json")
    submission = read(directory / "submission.json")
    report = read(directory / "report.json")
    requests = [read(p) for p in sorted((directory / "repair").glob("request-*.json"))]
    call_rounds = {}
    for number, request in enumerate(requests, 1):
        for message in request["Messages"]:
            for call in message.get("Calls", []):
                call_rounds.setdefault(call["CallId"], number - 1)
    tools = collections.Counter()
    errors = []
    first_edit = None
    baseline_checks = redundant_builds = repeated_lines = 0
    edited = False
    current_pass = False
    seen_lines = set()
    for line in (directory / "repair" / "events.jsonl").read_text().splitlines():
        event = json.loads(line)
        if "Result" not in event:
            continue
        result = event["Result"]
        tool = result["ToolId"]
        content = (result.get("Result") or {}).get("Content", {})
        tools[tool] += 1
        if content.get("error"):
            errors.append({"Tool": tool, "Error": content["error"]})
        if tool in ("build", "verify_examples") and not edited:
            baseline_checks += 1
        if tool == "build" and current_pass:
            redundant_builds += 1
        if tool in ("replace_lines", "replace_text") and content.get("written"):
            edited = True
            current_pass = False
            if first_edit is None:
                first_edit = call_rounds.get(result["InvocationId"], len(requests))
        if tool == "verify_examples":
            current_pass = bool(content.get("Checks")) and all(c["Passed"] for c in content["Checks"])
        if tool == "read_file" and "sourceHash" in content:
            # Count overlapping lines only when the exact same file version was read.
            for n in range(content["startLine"], content["startLine"] + len(content["content"].splitlines())):
                key = (content["sourceHash"], n)
                repeated_lines += key in seen_lines
                seen_lines.add(key)
    tool_schema = json.dumps(requests[0]["Tools"], sort_keys=True, ensure_ascii=False).encode()
    return {
        "Run": directory.name,
        "Workflow": profile.get("WorkflowVersion", "static-instructions"),
        "Manifest": {k: v for k, v in manifest.items() if k.endswith("Hash")},
        "Profile": profile,
        "ToolsHash": hashlib.sha256(tool_schema).hexdigest().upper(),
        "Outcome": submission["Outcome"], "Status": report["Status"],
        "SkillLoaded": submission["SkillLoaded"],
        "ModelRequests": len(requests), "ElapsedSeconds": submission["ElapsedSeconds"],
        "FirstEditRequest": first_edit,
        "ToolCounts": dict(tools), "ToolErrors": errors,
        "UnchangedSourceBuildOrVerifyCalls": baseline_checks,
        "BuildCallsAfterPublicPass": redundant_builds,
        "RepeatedReadLinesForSameVersion": repeated_lines,
        "PublicPassForFinalSource": report["PublicPassForFinalSource"],
        "FinalChecksPassed": sum(c["Passed"] for c in report["Checks"]),
        "FinalChecksTotal": len(report["Checks"]),
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("runs", type=Path, nargs="+")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    result = {"Schema": "historical-workflow-observations.v1", "Runs": [summarize(p) for p in args.runs]}
    args.output.write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n")
    for row in result["Runs"]:
        print(row["Run"], row["Workflow"], row["Outcome"], "requests=", row["ModelRequests"],
              "first-edit=", row["FirstEditRequest"], "baseline-checks=", row["UnchangedSourceBuildOrVerifyCalls"],
              "repeat-lines=", row["RepeatedReadLinesForSameVersion"],
              "final=", f'{row["FinalChecksPassed"]}/{row["FinalChecksTotal"]}')


if __name__ == "__main__":
    main()
