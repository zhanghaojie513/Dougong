"""Replay frozen parent-only equality observations for the SDK sandbox bridge."""

from select59 import root, study, edit
from observed59 import discover, project
from probe import suppress
from causal import observe


def replay(task, files=None):
    return study.run(dict(task, plain_assertions=True), origins=True, replacements=files or None)


def observation_rows(task, run, ordinary, selected, plans):
    rows = {r["Id"]: r for r in observe(task, run, ordinary, selected)}
    witnesses = list(project(task, run, plans))
    study.check(len(witnesses) == sum(len(p["cases"]) for p in plans), "missing equality observation")
    for relation, witness in witnesses:
        test = witness["Test"]
        original_id = test if test in rows else test.split(":", 1)[1]
        original = rows[original_id]
        methods, links, _ = run["trace"][original_id]
        witness_methods = set(witness["SubjectPath"] + witness["ReferencePath"])
        witness_edges = [
            edge for edge in links if study.cross(edge) and all(m in witness_methods for m in edge)
        ]
        original["Methods"] = sorted(set(original["Methods"]) | witness_methods)
        original["Covered"] = True
        outcome = "passed" if witness["Actual"] == witness["Expected"] else "failed"
        rows[test] = dict(original, Id=test, Relation=relation, Witness=witness, Outcome=outcome,
                          Failure="" if outcome == "passed" else "repository-relation-mismatch",
                          Methods=sorted(witness_methods), Edges=witness_edges)
    return list(rows.values())


def audit(task):
    directory = study.job(task)
    ordinary = study.read(directory / "before")
    surface = study.read(directory / "surface")
    slots = {s["key"]: s for s in surface["slots"]}
    a, b = replay(task), replay(task)
    study.check(a["application"] and b["application"] and a["tests"].keys() == ordinary["tests"].keys(), "unstable application")
    plans = discover(task, a, slots, surface["slots"][0]["key"])
    study.check(plans == discover(task, b, slots, surface["slots"][0]["key"]), "equality discovery drift")

    def rows(run):
        return observation_rows(task, run, ordinary, set(slots), plans)

    original = rows(a)
    study.check(original == rows(b), "baseline evidence drift")
    controls = []
    roots = [p["site"][2 if p["forward"] else 3] for p in plans]
    for method in list(dict.fromkeys(roots))[:5]:
        try:
            replacements = suppress(task, slots[method])
            first, second = [rows(replay(task, replacements)) for _ in range(2)]
            if first == second:
                controls.append(dict(Method=method, First=first, Second=second))
        except (ValueError, KeyError, SyntaxError, OSError, study.subprocess.SubprocessError):
            continue
    restored = rows(replay(task)) if controls else rows(b)
    study.pin(directory / "audit", dict(Snapshot=task["base"], Original=original, Restored=restored,
                                       Controls=controls), True)
    study.pin(directory / "observation-plan", plans, True)


def candidate(task, files, edits, receipt, arm):
    directory = study.job(task)
    old = study.read(directory / "before")
    slots = {s["key"] for s in study.read(directory / "surface")["slots"]}
    plans = study.read(directory / "observation-plan")

    def rows(replacements):
        return observation_rows(task, replay(task, replacements), old, slots, plans)

    changed = [rows(files), rows(files), rows(None)]
    omissions = {path: [rows({p: value for p, value in files.items() if p != path}) for _ in range(2)]
                 for path in files} if len(files) > 1 else {}
    directory = directory / arm
    directory.mkdir(exist_ok=True)
    study.pin(directory / "patched", changed, True)
    study.pin(directory / "methods", edits, True)
    study.pin(directory / "omitted", omissions, True)
    study.pin(directory / "checked", dict(sdk=dict(files=len(files), response=receipt["response"],
                                                   input=receipt["input"], output=receipt["output"])), True)
