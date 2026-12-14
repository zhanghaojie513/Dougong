"""Describe scored failure recurrence across identical v4 development configurations.

Only reads completed reports. Infrastructure failures remain unscored. Repeated
patterns are descriptive signals, not a significance test or a Skill-effect claim.
"""
import argparse
import collections
import hashlib
import json
from pathlib import Path
import re


def read(path):
    return json.loads(path.read_text())


def digest(value):
    return hashlib.sha256(json.dumps(value, sort_keys=True, ensure_ascii=False).encode()).hexdigest().upper()


def analyze(directories):
    identity_fields = ["Adapter", "SubmissionPolicy", "SystemHash", "WorkflowVersion", "WorkflowPolicyHash",
                       "SkillHash", "CatalogSha256", "RunnerHash", "AgentHash", "AiHash", "SyntaxPolicy",
                       "SyntaxParserHash", "SyntaxCoreHash", "WireArgumentPolicy", "EditPolicy", "Seconds",
                       "Rounds", "ModelCalls", "Builds", "PublicVerifications"]
    identity = profiles = None
    inputs = {}
    rows = []
    for directory in directories:
        manifest = read(directory / "manifest.json")
        report = read(directory / "report.json")
        if not report["Complete"] or len(report["Trials"]) != report["ExpectedTrials"]:
            raise ValueError("Incomplete batch: " + str(directory))
        current = {k: manifest[k] for k in identity_fields}
        if identity is None:
            identity = current
        if current != identity:
            raise ValueError("Configuration mismatch: " + str(directory))
        if not read(directory / "controls.json")["Passed"]:
            raise ValueError("Controls failed: " + str(directory))
        for trial in report["Trials"]:
            path = Path(trial["Directory"])
            profile = read(path / "model-profile.json")
            if profiles is None:
                profiles = profile
            if profiles != profile:
                raise ValueError("Model profile mismatch: " + str(path))
            request = read(path / "repair/request-01.json")
            input_hash = digest(request)
            if inputs.setdefault(trial["Task"], input_hash) != input_hash:
                raise ValueError("Initial request mismatch for task " + trial["Task"])
            result = read(path / "report.json")
            scored = trial["Status"] in ("passed", "task-failed")
            patterns = set()
            if scored:
                for check in result["Checks"]:
                    if check["Passed"]:
                        continue
                    if check["Name"] == "build":
                        codes = set(re.findall(r"error (CS\d+):", check["Actual"]))
                        patterns.update("build:" + code for code in codes or {"unknown"})
                    else:
                        patterns.add("case:" + check["Name"])
            rows.append({"Batch": directory.name, **trial, "Scored": scored, "FailurePatterns": sorted(patterns), "InitialRequestHash": input_hash})
    summaries = []
    for task in sorted({r["Task"] for r in rows}):
        trials = [r for r in rows if r["Task"] == task]
        patterns = collections.defaultdict(list)
        for trial in trials:
            for pattern in trial["FailurePatterns"]:
                patterns[pattern].append({"Batch": trial["Batch"], "Repeat": trial["Repeat"], "Directory": trial["Directory"]})
        summaries.append({"Task": task, "Attempted": len(trials), "Scored": sum(t["Scored"] for t in trials),
                          "Passed": sum(t["Status"] == "passed" for t in trials), "Failed": sum(t["Status"] == "task-failed" for t in trials),
                          "Unscored": sum(not t["Scored"] for t in trials),
                          "FailurePatterns": dict(patterns), "RepeatedPatterns": {k: v for k, v in patterns.items() if len(v) >= 2}})
    return {"Schema": "corpus-v4-repeat-analysis.v1", "ConfigurationMatches": True, "Configuration": identity,
            "ModelProfile": profiles, "Batches": [p.name for p in directories], "TaskSummaries": summaries, "Trials": rows,
            "Conclusion": "Descriptive development recurrence only; no significance, generalization or Skill-improvement claim. Unscored trials excluded from failure patterns."}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("batches", type=Path, nargs="+")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    result = analyze(args.batches)
    args.output.write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n")
    for task in result["TaskSummaries"]:
        print(task["Task"], "scored", task["Scored"], "passed", task["Passed"], "failed", task["Failed"], "unscored", task["Unscored"],
              "repeated", {k: len(v) for k, v in task["RepeatedPatterns"].items()})


if __name__ == "__main__":
    main()
