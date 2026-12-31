"""Run frozen live arms first. An independent command opens held-out tests afterward."""

import time
import json
import subprocess
import sys
from tempfile import TemporaryDirectory
from pathlib import Path
from collections import Counter
from concurrent.futures import ThreadPoolExecutor

from select59 import here, root, study
from audit59 import audit, candidate
import run58
import delta
import generate
import joint

for module in (run58, delta, generate, joint):
    module.root = root

exe = here.parent / "bin/Release/net11.0/auto-harness-live"
modes = ("single", "graph")
errors = (ValueError, KeyError, TypeError, SyntaxError, OSError, subprocess.SubprocessError)


def freeze(waves):
    all_records = [r for wave in waves for r in study.read(root / wave)]
    distinct = {}
    for row in all_records:
        if "task" in row:
            distinct.setdefault(row["repo"].split("/")[0].lower(), row)
    selected = list(distinct.values())
    study.pin(root / "cohort", [r["task"] for r in selected], True)
    study.pin(root / "hidden", {r["task"]["base"]: r["hidden"] for r in selected}, True)
    study.pin(root / "screen-summary", dict(
        candidates=len(all_records), uniqueRepositories=len({r["repo"].lower() for r in all_records}),
        reasons=Counter(r["reason"] for r in all_records),
        waves=[dict(name=wave, reasons=Counter(r["reason"] for r in study.read(root / wave))) for wave in waves]), True)
    print(len(selected), flush=True)


def sdk(arm="audit", directory=root):
    return {r["id"]: r for r in json.loads(subprocess.check_output([exe, "transfer59", arm, directory]))}


def stable(task, files=None, *, blind=False):
    first, second = [study.run(task, blind=blind, replacements=files or None) for _ in range(2)]
    def projection(run):
        return dict(run, trace={test: data[:2] for test, data in run["trace"].items()})

    study.check(projection(first) == projection(second) and first["application"], "application replay drift")
    return first


def paid(task, arm, mode, replay_candidate):
    directory = study.job(task)
    cached = directory / (arm + ".row")
    payload = run58.payload(task, mode)
    if replay_candidate:
        observations = study.read(directory / "audit")["Original"]
        data = json.loads(payload["messages"][0]["content"])
        evidence = {
            (row["Witness"]["Subject"], row["Witness"]["Reference"], row["Id"].split("[", 1)[0])
            for row in observations if row.get("Witness") and row["Outcome"] == "failed"
        }
        data["parent_equality_failures"] = sorted(evidence)
        payload["messages"][0]["content"] = study.encode(data).decode()
    request = study.digest(payload)
    if cached.exists():
        row = study.read(cached)
        study.check(row["request"] == request and row["mode"] == mode, "cached fixed request drift")
        return row
    intent = directory / (arm + ".request")
    answer = directory / (arm + ".answer")
    if answer.exists():
        study.check(study.read(intent) == request, "receipt request drift")
        receipt = study.read(answer)
    elif intent.exists():
        study.check(study.read(intent) == request, "receipt request drift")
        receipt = dict(error="interrupted")
        study.pin(answer, receipt, True)
    else:
        with intent.open("xb") as stream:
            stream.write(study.encode(request))
        receipt = study.send(study.models[1], payload)
        study.pin(answer, receipt, True)
    row = dict(arm=arm, mode=mode, request=request, response=study.digest(receipt), model=receipt.get("model"),
               input=receipt.get("input", 0), output=receipt.get("output", 0), state="invalid", files=0,
               seconds=receipt.get("seconds"))
    if "error" in receipt or row["model"] != study.models[1] or row["input"] <= 0 or row["output"] <= 0:
        row["state"] = "provider-error"
    elif change := run58.patch(task, mode, receipt):
        files, edits = change
        row["files"] = len(files)
        try:
            baseline = study.read(directory / "before")
            patched = stable(task, files)
            row["state"] = "preserved" if (baseline["tests"] == patched["tests"]
                                           and baseline["errors"] == patched["errors"]
                                           and patched["application"]) else "regression"
            if replay_candidate:
                candidate(task, files, edits, row, arm)
        except errors:
            row["state"] = "unstable"
    study.pin(cached, row, True)
    print(task["repo"], arm, mode, row["state"], row["input"] + row["output"], flush=True)
    return row


def capture(task):
    then = time.monotonic()
    try:
        audit(task)
        return dict(base=task["base"], seconds=round(time.monotonic() - then, 3))
    except errors as e:
        return dict(base=task["base"], seconds=round(time.monotonic() - then, 3), error=type(e).__name__)


def prefetch(wave):
    tasks = [r["task"] for r in study.read(root / wave) if "task" in r]
    with TemporaryDirectory(prefix="fixed-prefetch-", dir=root) as d:
        directory = Path(d)
        (directory / "work").symlink_to(root / "work", target_is_directory=True)
        study.pin(directory / "cohort", tasks, True)
        captures = [capture(task) for task in tasks]
        gates = sdk(directory=directory)
        study.pin(root / ("capture-" + wave), captures, True)
        for task in tasks:
            for mode in modes:
                paid(task, mode, mode, gates[task["base"]]["Feedback"] == "invalid-edit")


def train(tasks):
    if not (root / "capture").exists():
        prefetched = {r["base"]: r for path in root.glob("capture-selection*") for r in study.read(path)}
        with ThreadPoolExecutor(3) as pool:
            study.pin(root / "capture", list(pool.map(
                lambda task: prefetched.get(task["base"]) or capture(task), tasks)), True)
    gates = sdk()
    study.pin(root / "gates", gates, True)
    fixed = {}
    online = {}
    for task in tasks:
        key = task["base"]
        admitted = gates[key]["Feedback"] == "invalid-edit"
        fixed[key] = {mode: paid(task, mode, mode, admitted) for mode in modes}
    histories = {"online": [], "paired": []}
    paired = {}
    for task in tasks:
        key = task["base"]
        gate = gates[key]["Feedback"]
        # The zero-token invalid edit here is the offline harness's request for generation.
        if gate != "invalid-edit":
            online[key] = dict(state=gate, input=0, output=0, files=0)
            paired[key] = dict(state=gate, input=0, output=0, files=0)
            continue
        for arm, history in histories.items():
            mode = run58.choose(task, history)
            history_hash = study.digest(history)
            if arm == "online":
                row = paid(task, arm, mode, True)
                feedback = sdk(arm)[key]["Feedback"]
                online[key] = dict(row, feedback=feedback, history=history_hash)
            else:
                row = fixed[key][mode]
                feedback = sdk(mode)[key]["Feedback"]
                paired[key] = dict(row, feedback=feedback, history=history_hash)
            history.append(dict(Family=task["repo"].split("/")[0].lower(), Solver=mode,
                                Tokens=row["input"] + row["output"] or None,
                                Retained=feedback == "reproduced-repair"))
    study.pin(root / "sealed", dict(fixed=fixed, online=online, paired=paired), True)


def grade(tasks):
    sealed = study.read(root / "sealed")
    overlay = study.read(root / "hidden")
    results = []
    for task in tasks:
        key = task["base"]
        before = study.read(study.job(task) / "before")
        isolated = dict(task, **overlay[key])
        row = dict(base=key, repo=task["repo"], results={})
        try:
            old = stable(isolated, blind=True)
            targets = {k for k, v in old["tests"].items() if v == "failed" and before["tests"].get(k) != "failed"}
            study.check(targets, "no stable withheld failure")
            row["withheldFailures"] = len(targets)
            arms = dict(sealed["fixed"][key], online=sealed["online"][key], paired=sealed["paired"][key])
            def scored(change):
                new = stable(isolated, change, blind=True)
                return (new["tests"].keys() == old["tests"].keys()
                        and all(new["tests"][k] == ("passed" if k in targets else status)
                                and (k in targets or old["errors"].get(k) == new["errors"].get(k))
                                for k, status in old["tests"].items()))

            row["ablation"] = {}
            for name, receipt in arms.items():
                passed = False
                if receipt["files"] and receipt.get("state") == "preserved":
                    original = study.read(study.job(task) / (receipt["arm"] + ".answer"))
                    study.check(study.digest(original) == receipt["response"], "receipt changed")
                    change = run58.patch(task, receipt["mode"], original)
                    if change:
                        try:
                            passed = scored(change[0])
                            if passed and len(change[0]) > 1:
                                omissions = {}
                                for path in change[0]:
                                    partial = {p: value for p, value in change[0].items() if p != path}
                                    omitted = stable(isolated, partial, blind=True)
                                    omissions[path] = any(
                                        omitted["tests"].get(k) == "failed" and
                                        omitted["errors"].get(k) == old["errors"].get(k) for k in targets)
                                row["ablation"][name] = omissions
                        except errors:
                            pass
                row["results"][name] = passed
        except errors as e:
            row["unscorable"] = str(e)[:80] if type(e) is ValueError else type(e).__name__
        results.append(row)
    study.pin(root / "grades", results, True)
    print(json.dumps(results), flush=True)


def report(tasks):
    sealed = study.read(root / "sealed")
    grades = study.read(root / "grades")
    gates = study.read(root / "gates")
    capture_rows = {r["base"]: r for r in study.read(root / "capture")}
    runs = []
    for task, score in zip(tasks, grades, strict=True):
        key = task["base"]
        study.check(score["base"] == key, "grade order")
        baseline = study.read(study.job(task) / "before")
        receipts = dict(sealed["fixed"][key], online=sealed["online"][key], paired=sealed["paired"][key])
        runs.append(dict(repo=task["repo"], base=key, tests=len(baseline["tests"]), gate=gates[key],
                         capture=capture_rows[key], score=score, receipts=receipts))
    print(json.dumps(dict(screen=study.read(root / "screen-summary"), runs=runs), ensure_ascii=False, indent=2))


if __name__ == "__main__":
    operation = sys.argv[1]
    if operation == "freeze":
        freeze(sys.argv[2:])
    elif operation == "prefetch":
        prefetch(sys.argv[2])
    else:
        tasks = study.read(root / "cohort")
        {"train": train, "grade": grade, "report": report}[operation](tasks)
