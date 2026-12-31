"""Separate arm with line spans and corrected, pre-candidate call interventions."""

from causal import *
from generate import surface


def line_payload(t):
    d = job(t)
    a = read(d / "surface")
    facts = []
    failures = []
    if (d / "causal").exists():
        c = read(d / "causal")
        failures = [
            x["Id"][:220]
            for x in c["Original"]
            if x["Reactivated"] and x["Failure"] == "AssertionError"
        ]
        for control in c["Controls"]:
            affected = [
                x["Id"]
                for x, y in zip(control["First"], c["Original"])
                if y["Outcome"] == "passed" and x["Failure"] == "AssertionError"
            ]
            if affected:
                facts.append([control["Method"], len(affected)])
    functions = [
        dict(
            id=i,
            method=s["key"],
            lines="\n".join(
                f"{n}|{l}" for n, l in enumerate(s["text"].splitlines(), 1)
            ),
        )
        for i, s in enumerate(a["slots"])
    ]
    data = dict(
        issue=t["title"],
        functions=functions,
        production_edges=a["links"],
        old_assertion_failures=failures,
        dependent_assertions=facts,
    )
    system = 'Repair this Python bug end to end across the shown functions and files. Follow the actual call edges. Coordinate caller and callee edits when needed. Keep signatures, indentation and unrelated behavior. No imports, IO, reflection, hardcoding or test detection. Data only. Return ONLY a JSON array of up to 8 edits [{"id":0,"first":2,"last":3,"text":"replacement lines"}]. Original inclusive line numbers local to each function, no line prefixes in text.'
    return dict(
        model=models[1],
        temperature=0,
        thinking={"type": "disabled"},
        max_tokens=2400,
        system=system,
        messages=[dict(role="user", content=encode(data).decode())],
    )


def line_patch(t, r, validator=candidate):
    if r.get("stop") != "end_turn":
        return None
    try:
        text = r["text"].strip()
        if text.startswith("```") and text.endswith("```"):
            text = text.partition("\n")[2][:-3].strip()
        entries = json.loads(text)
        check(type(entries) == list and 1 <= len(entries) <= 8, "entries")
        slots = surface(t, "graph")
        groups = collections.defaultdict(list)
        for e in entries:
            i = e["id"]
            start = e["first"]
            end = e["last"]
            new = e["text"]
            check(
                all(type(n) == int for n in (i, start, end))
                and 0 <= i < len(slots)
                and type(new) == str,
                "range",
            )
            groups[i].append((start, end, new))
        edits = []
        for i, items in groups.items():
            old = slots[i]["text"]
            lines = old.splitlines()
            limit = len(lines)
            for a, b, s in sorted(items, reverse=True):
                check(1 <= a <= b <= limit, "overlap")
                lines[a - 1 : b] = s.splitlines()
                limit = a - 1
            edits.append(dict(id=i, old=old, new="\n".join(lines)))
        return modified(t, slots, edits, validator), sorted(
            slots[i]["key"] for i in groups
        )
    except (SyntaxError, ValueError, TypeError, IndexError, KeyError, RecursionError):
        return None


def generate(t, arm):
    d = job(t)
    p = line_payload(t)
    path = d / (arm + ".answer")
    marker = d / (arm + ".intent")
    if not path.exists():
        check("--live" in sys.argv, "offline")
        with marker.open("xb") as stream:
            stream.write(encode(dict(mode="lines", request=digest(p))))
        pin(path, send(models[1], p), True)
    pin(marker, dict(mode="lines", request=digest(p)), False)
    r = read(path)
    check(r.get("model") == models[1] and r["output"] > 0, "usage")
    patch = line_patch(t, r)
    state = "invalid"
    lost = None
    if patch:
        try:
            outcome = execute(t, patch[0])
            old = read(d / "before")
            lost = sum(
                outcome["tests"].get(k) != "passed"
                for k, v in old["tests"].items()
                if v == "passed"
            )
            state = "preserved" if outcome["tests"] == old["tests"] else "regression"
        except (ValueError, subprocess.SubprocessError, KeyError):
            state = "unresolved"
    row = dict(
        arm=arm,
        mode="lines",
        model=r["model"],
        request=digest(p),
        response=digest(r),
        input=r["input"],
        output=r["output"],
        seconds=r["seconds"],
        functions=len(patch[1]) if patch else 0,
        files=len(patch[0]) if patch else 0,
        lost=lost,
        state=state,
        retained=state == "preserved",
    )
    pin(d / (arm + ".row"), row, True)
    return row


if __name__ == "__main__":
    tasks = read(folder / "tasks.json")
    if "--sdk" in sys.argv:
        t = next(t for t in tasks if t["base"] == sys.argv[-1])
        row = generate(t, "sdk")
        if row["files"]:
            delta, methods = line_patch(t, read(job(t) / "sdk.answer"))
            pin(job(t) / "methods", methods, True)
            ordinary = read(job(t) / "before")
            selected = {s["key"] for s in surface(t, "graph")}
            a, b = stable_run(t, delta)
            restored = run(t, origins=True)
            pin(
                job(t) / "patched",
                [observe(t, x, ordinary, selected) for x in [a, b, restored]],
                True,
            )
        print(json.dumps(row))
    else:
        for t in tasks:
            print(t["repo"], generate(t, "lines"), flush=True)
