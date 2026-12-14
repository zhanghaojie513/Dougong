"""Check report rejection and no-signal behavior without calling a model.

Run after a completed baseline: python3 .../check_comparison.py /absolute/report.json
The candidate reports here are synthetic controls, never model-effect evidence.
"""

import copy
import json
import pathlib
import subprocess
import sys
import tempfile


def main():
    baseline_path = pathlib.Path(sys.argv[1]).resolve()
    baseline = json.loads(baseline_path.read_text())
    root = pathlib.Path(__file__).resolve().parents[2]
    dll = pathlib.Path(__file__).resolve().parent / "bin/Release/net11.0/Dougong.Evolution.Experiment.dll"
    controls = pathlib.Path(tempfile.mkdtemp(prefix="comparison-controls-", dir=root / "artifacts/evolution"))
    candidate = copy.deepcopy(baseline)
    candidate.update(Arm="candidate", ParentSkillHash=baseline["SkillHash"], SkillHash="synthetic-control")
    cases = [("compatible-control", candidate, 0)]
    for name, key, value in [
        ("different-model", "Model", "other-model"),
        ("different-endpoint", "ProviderOrigin", "https://other.invalid/path"),
        ("different-mode", "Mode", "discovery" if baseline["Mode"] == "diagnostic" else "diagnostic"),
        ("different-thinking-profile", "ThinkingMode", "provider-default" if baseline.get("ThinkingMode") == "disabled" else "disabled"),
        ("different-feedback-profile", "FeedbackMode", "build-only" if baseline.get("FeedbackMode") == "public-examples" else "public-examples"),
        ("different-suite", "SuiteHash", "other-suite"),
        ("different-harness", "HarnessHash", "other-harness"),
        ("wrong-parent", "ParentSkillHash", "other-parent"),
        ("unknown-schema", "Schema", "future-version"),
    ]:
        changed = copy.deepcopy(candidate)
        changed[key] = value
        cases.append((name, changed, 2))
    missing = copy.deepcopy(candidate)
    missing["Trials"] = missing["Trials"][:-1]
    cases.append(("incomplete-report", missing, 2))
    duplicate = copy.deepcopy(candidate)
    duplicate["Trials"][-1] = duplicate["Trials"][0]
    cases.append(("duplicated-trial", duplicate, 2))
    infrastructure = copy.deepcopy(candidate)
    infrastructure["Trials"][0]["Status"] = "infrastructure-failed"
    cases.append(("infrastructure-is-not-task-failure", infrastructure, 2))
    results = []
    for name, data, expected in cases:
        path = controls / (name + ".json")
        path.write_text(json.dumps(data))
        proc = subprocess.run(["dotnet", str(dll), "compare", str(baseline_path), str(path)],
                              capture_output=True, text=True, timeout=15)
        passed = proc.returncode == expected
        results.append({"name": name, "passed": passed, "exit_code": proc.returncode})
        print(("PASS " if passed else "FAIL ") + name)
    if all(t["Status"] == "passed" for t in baseline["Trials"]):
        proc = subprocess.run(["dotnet", str(dll), "propose", str(baseline_path)],
                              capture_output=True, text=True, timeout=15)
        passed = proc.returncode == 2 and "NO CANDIDATE" in proc.stdout
        results.append({"name": "no-signal-does-not-generate", "passed": passed, "exit_code": proc.returncode})
        print(("PASS " if passed else "FAIL ") + "no-signal-does-not-generate")
    (controls / "checks.json").write_text(json.dumps(results, indent=2))
    print(f"COMPARISON-CHECKS: {sum(r['passed'] for r in results)}/{len(results)}; evidence={controls}")
    return 0 if all(r["passed"] for r in results) else 1


if __name__ == "__main__":
    sys.exit(main())
