"""Compile pinned historical source controls, without model or network-provider calls."""
import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import subprocess
import uuid
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parents[3]
CORPUS = Path(__file__).resolve().parent


def digest(data):
    return hashlib.sha256(data).hexdigest().upper()


def git(*args):
    return subprocess.check_output(["git", *args], cwd=ROOT)


def save(path, value):
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n")


def source(revision, item):
    data = git("show", revision + ":" + item["Path"])
    if digest(data) != item["Sha256"] or git("rev-parse", revision + ":" + item["Path"]).decode().strip() != item["Blob"]:
        raise ValueError("Pinned source mismatch: " + item["Path"])
    return data


def process(directory, command, log, timeout=60):
    # Builds and fixture child processes must not inherit model credentials.
    env = {k: v for k, v in os.environ.items() if not any(word in k.upper() for word in ("KEY", "TOKEN", "SECRET"))}
    result = subprocess.run(command, cwd=directory, env=env, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=timeout)
    (directory / log).write_text(result.stdout)
    if result.returncode:
        raise RuntimeError(f"Process failed ({result.returncode}); see {directory / log}")
    return result.stdout


def validate_catalog(catalog):
    tasks = catalog["Tasks"]
    assert len({t["Id"] for t in tasks}) == len(tasks)
    assert len({t["IndependenceGroup"] for t in tasks}) == len(tasks), "Repair commits must not cross splits"
    assert len({t["TargetBefore"]["Path"] for t in tasks}) == len(tasks), "Components must not cross splits"
    assert all(sum(t["Split"] == split for t in tasks) == 2 for split in ("development", "validation", "final-holdout"))
    frozen = catalog["FrozenWorkflow"]
    assert digest((CORPUS / frozen["SourceFile"]).read_bytes()) == frozen["SourceSha256"], "Frozen workflow changed"
    for task in tasks:
        assert git("rev-parse", task["After"] + "^").decode().strip() == task["Before"]
        assert digest((CORPUS / task["Driver"]).read_bytes()) == task["DriverSha256"], "Driver changed after catalog freeze"
        for support in task["SupportFiles"]:
            assert source(task["Before"], support) == source(task["After"], support), "Support dependency changed across fix"


def check_task(task, output, repeats):
    results = []
    for label in ("before", "fixed"):
        directory = output / task["Id"] / label
        directory.mkdir(parents=True)
        revision = task["Before"] if label == "before" else task["After"]
        target = task["TargetBefore"] if label == "before" else task["TargetAfter"]
        sources = [(revision, target), *[(task["SupportRevision"], dep) for dep in task["SupportFiles"]]]
        names = set()
        for rev, item in sources:
            name = Path(item["Path"]).name
            assert name not in names, "Duplicate source basenames"
            names.add(name)
            (directory / name).write_bytes(source(rev, item))
        (directory / "Driver.cs").write_bytes((CORPUS / task["Driver"]).read_bytes())
        (directory / "task.md").write_text(task["Contract"] + "\n")
        # Stop implicit parent props imports; no project references to current/fixed SDK binaries.
        (directory / "Directory.Build.props").write_text("<Project />\n")
        packages = "".join(f'<PackageReference Include="{escape(k)}" Version="{escape(v)}"/>' for k, v in task["Packages"].items())
        project = '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><TreatWarningsAsErrors>true</TreatWarningsAsErrors><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally><IsPackable>false</IsPackable><NuGetAudit>false</NuGetAudit></PropertyGroup><ItemGroup>' + packages + '</ItemGroup></Project>'
        (directory / "Fixture.csproj").write_text(project)
        process(directory, ["dotnet", "restore", "Fixture.csproj", "--ignore-failed-sources", "--nologo"], "restore.txt")
        process(directory, ["dotnet", "build", "Fixture.csproj", "--no-restore", "--nologo", "-v", "quiet"], "build.txt")
        assembly = directory / "bin/Debug/net11.0/Fixture.dll"
        for cases in ("public", "acceptance"):
            expected_failures = task["ExpectedBeforeFailures"][cases] if label == "before" else []
            for repeat in range(1, repeats + 1):
                text = process(directory, ["dotnet", str(assembly), cases], f"{cases}-{repeat}.txt", timeout=20)
                checks = json.loads(text)
                assert [c["Name"] for c in checks] == task["Cases"][cases], "Missing or extra checks"
                assert all(type(c["Passed"]) is bool for c in checks), "Non-boolean check outcome"
                failed = [c["Name"] for c in checks if not c["Passed"]]
                valid = failed == expected_failures
                results.append({"Revision": label, "Cases": cases, "Repeat": repeat, "ExpectedFailures": expected_failures, "Checks": checks, "Valid": valid})
                print(task["Id"], label, cases, f"repeat={repeat}", f"{len(checks) - len(failed)}/{len(checks)}", "CONTROL OK" if valid else "CONTROL MISMATCH", flush=True)
    return {"Task": task["Id"], "Split": task["Split"], "Passed": all(r["Valid"] for r in results), "Controls": results}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--split", choices=["all", "development", "validation", "final-holdout"], default="development")
    parser.add_argument("--repeats", type=int, choices=[1, 2, 3], default=2)
    args = parser.parse_args()
    catalog = json.loads((CORPUS / "catalog.json").read_text())
    validate_catalog(catalog)
    stamp = datetime.now(timezone.utc).strftime("%Y%m%d-%H%M%S")
    output = ROOT / "artifacts/evolution" / f"{stamp}-corpus-controls-{uuid.uuid4().hex[:8]}"
    output.mkdir(parents=True)
    save(output / "catalog.json", catalog)
    report = {"Schema": "historical-corpus-controls.v1", "CatalogSha256": digest((CORPUS / "catalog.json").read_bytes()), "RunnerSha256": digest(Path(__file__).read_bytes()), "Split": args.split, "Repeats": args.repeats, "ModelCalls": 0, "Tasks": [], "Complete": False}
    print("CORPUS:", output, flush=True)
    try:
        for task in catalog["Tasks"]:
            if args.split != "all" and task["Split"] != args.split:
                continue
            report["Tasks"].append(check_task(task, output, args.repeats))
            save(output / "report.json", report)
        report["Complete"] = True
        report["Passed"] = all(t["Passed"] for t in report["Tasks"])
    except (AssertionError, ValueError, RuntimeError, subprocess.SubprocessError) as error:
        report["Passed"] = False
        report["InfrastructureError"] = str(error)
        print("CORPUS FAILED:", str(error), flush=True)
    save(output / "report.json", report)
    print("CORPUS RESULT:", "passed" if report["Passed"] else "failed", flush=True)
    return 0 if report["Passed"] else 2


if __name__ == "__main__":
    raise SystemExit(main())
