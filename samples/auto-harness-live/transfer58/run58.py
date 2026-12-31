"""Fixed requests, online dispatch and a separate replay using only fixed responses."""

from screen import *
from delta import line_patch, review, line_payload

sys.path.insert(0, str(folder.parent / "transfer57"))
from online import choose
from joint import request_joint, joint_patch
from study import digest, send, models, encode
from edit import execute


def cohort(final=False):
    records = []
    tasks = []
    blind = []
    seen = set()
    names = read(root / "names.json") + read(root / "extra.json")
    early = [
        n
        for n in names
        if (f := root / (n.replace("/", "--") + ".early")).exists() and read(f)["pair"]
    ]
    for n in early + [n for n in names if n not in early]:
        f = root / n.replace("/", "--")
        if not Path(str(f) + ".screen").exists():
            break
        r = read(Path(str(f) + ".screen"))
        if r["reason"] == "no match" and r["log"]:
            retry = Path(str(f) + ".retry")
            first = Path(str(f) + ".early")
            if first.exists() and read(first)["pair"]:
                retry = first
            if not retry.exists():
                break
            r = read(retry)
        data = {k: v for k, v in r.items() if k != "pair"}
        records.append(data)
        if not r["pair"]:
            continue
        t, b = r["pair"]
        org = n.split("/")[0].lower()
        if re.search(r"\blive tests?\b", t["title"], re.I):
            data["reason"] = "external service tests"
            continue
        if not entry(t):
            data["reason"] = "test-only entry"
            continue
        if org in seen or len(tasks) >= 12:
            data["reason"] = "duplicate or budget"
            continue
        seen.add(org)
        tasks.append(t)
        blind.append(b)
    if final:
        check(
            len(records)
            == len(read(root / "names.json")) + len(read(root / "extra.json")),
            "incomplete",
        )
        if (root / "wave1").exists():
            check(tasks[: len(read(root / "wave1"))] == read(root / "wave1"), "prefix")
        pin(folder / "cohort.json", tasks, True)
        pin(folder / "screen.json", records, True)
        pin(root / "hidden", blind, True)
    return tasks


def payload(t, mode):
    if mode == "joint":
        return request_joint(t)
    p = line_payload(t)
    m = p["messages"][0]
    body = json.loads(m["content"])
    if mode == "single":
        body["functions"] = body["functions"][:1]
        body["production_edges"] = []
    else:
        p[
            "system"
        ] += " Trace the bug from caller to callee. If both sides must change, return all required edits as one atomic set. Do not add cosmetic or redundant edits."
    m["content"] = encode(body).decode()
    return p


def patch(t, mode, r):
    if mode == "joint":
        return joint_patch(t, r)
    result = line_patch(t, r, review)
    if (
        result
        and mode == "single"
        and result[1] != [read(job(t) / "surface")["slots"][0]["key"]]
    ):
        return None
    return result


def evaluate(t, arm, mode):
    d = job(t)
    p = payload(t, mode)
    f = d / (arm + ".answer")
    intent = d / (arm + ".request")
    if not f.exists():
        check("--live" in sys.argv, "missing receipt")
        with intent.open("xb") as w:
            w.write(encode(digest(p)))
        pin(f, send(models[1], p), True)
    check(read(intent) == digest(p), "request")
    r = read(f)
    if "error" in r:
        raise RuntimeError((r["error"], r.get("status")))
    check(r["model"] == models[1] and r["input"] > 0 and r["output"] > 0, "meter")
    dest = d / (arm + ".row")
    if dest.exists():
        row = read(dest)
        check(row["response"] == digest(r) and row["mode"] == mode, "drift")
        return row
    change = patch(t, mode, r)
    state = "invalid"
    files = methods = 0
    if change:
        delta, edits = change
        files = len(delta)
        methods = len(edits)
        try:
            old = read(d / "before")
            new = execute(t, delta)
            state = (
                "preserved"
                if new["tests"] == old["tests"] and new["errors"] == old["errors"]
                else "regression"
            )
        except (ValueError, subprocess.SubprocessError, OSError, KeyError):
            state = "unstable"
    row = dict(
        arm=arm,
        mode=mode,
        request=digest(p),
        response=digest(r),
        input=r["input"],
        output=r["output"],
        model=r["model"],
        state=state,
        files=files,
        methods=methods,
    )
    pin(dest, row, True)
    print(t["repo"], arm, mode, state, files, flush=True)
    return row


def play(tasks, arm):
    history = []
    choices = []
    for t in tasks:
        mode = arm if arm in ["single", "graph", "joint"] else choose(t, history)
        key = mode if arm == "paired" else arm
        row = evaluate(t, key, mode)
        choices.append(
            dict(mode=mode, response=row["response"], history=digest(history))
        )
        history.append(
            dict(
                Family=t["repo"].split("/")[0].lower(),
                Solver=mode,
                Tokens=row["input"] + row["output"],
                Retained=row["state"] == "preserved",
            )
        )
    return choices


if __name__ == "__main__":
    arm = sys.argv[1]
    if arm == "freeze":
        print(len(cohort(True)))
    elif arm in ["online", "single", "graph", "paired", "joint"]:
        pin(root / ("final-" + arm), play(read(folder / "cohort.json"), arm), True)
