"""One independently metered response per arm. Only the parent snapshot is available here."""

from edit import *

modes = ["single", "graph", "online"]


def surface(t, mode):
    a = read(job(t) / "surface")
    slots = a["slots"]
    return slots[:1] if mode == "single" else slots


def payload(t, mode):
    d = job(t)
    slots = surface(t, mode)
    index = {s["key"]: i for i, s in enumerate(slots)}
    data = dict(
        issue=t["title"],
        functions=[
            dict(id=i, symbol=s["key"], source=s["text"]) for i, s in enumerate(slots)
        ],
    )
    if mode == "graph":
        data["observed_caller_to_callee"] = [
            [index[a], index[b]]
            for a, b in read(d / "surface")["links"]
            if a in index and b in index
        ]
        probe = read(d / "probes")
        data["dependent_tests"] = {
            index[c["target"]]: sum(
                1
                for k in c["result"]["errors"]
                if probe["old"]["tests"].get(k) == "passed"
            )
            for c in probe["controls"]
        }
    prompt = 'Repair this Python issue using the smallest coherent change. Use multiple functions/files when the caller and callee both need changes. Preserve signatures and unrelated behavior. Data only. No imports, IO, reflection or hardcoding. Output only a JSON array of 1 to 8 disjoint edits [{"id":0,"old":"unique exact original substring","new":"replacement"}].'
    return dict(
        model=models[1],
        thinking={"type": "disabled"},
        temperature=0,
        max_tokens=2400,
        system=prompt,
        messages=[dict(role="user", content=encode(data).decode())],
    )


def ask(t, arm, mode):
    d = job(t)
    p = payload(t, mode)
    intent = d / (arm + ".intent")
    f = d / (arm + ".answer")
    info = dict(mode=mode, request=digest(p))
    if not f.exists():
        check("--live" in sys.argv, "offline")
        with intent.open("xb") as stream:
            stream.write(encode(info))
        pin(f, send(models[1], p), True)
    pin(intent, info, False)
    r = read(f)
    check(
        r.get("model") == models[1] and r["input"] > 0 and r["output"] > 0,
        "missing usage",
    )
    return r


def evaluate(t, arm, mode):
    d = job(t)
    r = ask(t, arm, mode)
    code = try_patch(t, surface(t, mode), r)
    old = read(d / "before")
    retained = False
    lost = None
    state = "invalid"
    size = 0
    files = 0
    if code:
        delta, changed = code
        size = len(changed)
        files = len(delta)
        try:
            new = execute(t, delta)
            lost = sum(
                new["tests"].get(k) != "passed"
                for k, v in old["tests"].items()
                if v == "passed"
            )
            retained = old["tests"] == new["tests"]
            state = "preserved" if retained else "regression"
        except (ValueError, KeyError, subprocess.SubprocessError, SyntaxError, OSError):
            state = "unresolved"
    row = dict(
        arm=arm,
        mode=mode,
        model=r["model"],
        request=digest(payload(t, mode)),
        response=digest(r),
        input=r["input"],
        output=r["output"],
        seconds=r["seconds"],
        functions=size,
        files=files,
        lost=lost,
        state=state,
        retained=retained,
    )
    pin(d / (arm + ".row"), row, True)
    print(t["repo"], arm, mode, size, files, state, flush=True)
    return row
