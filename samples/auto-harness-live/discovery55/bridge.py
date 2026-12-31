from find55 import *
from dispatch import request, patch, send, models

tasks = read(here / "tasks.json")
campaign = root / "campaign"
out = campaign / "live"
out.mkdir(parents=True, exist_ok=True)


def events(t, r, full=False):
    path = t["suite"][0]
    raw = git(t, "show", t["base"] + ":" + path)
    changes = git(t, "diff", "-U0", t["base"] + "^", t["base"], "--", path).decode(
        errors="replace"
    )
    changed = {
        n
        for i, j in re.findall(r"^@@ .*?\+(\d+)(?:,(\d+))? @@", changes, re.M)
        for n in range(int(i), int(i) + int(j or 1))
    }
    names = {
        f.name
        for f in ast.walk(ast.parse(raw))
        if isinstance(f, ast.FunctionDef)
        and any(f.lineno <= i <= f.end_lineno for i in changed)
    }
    rows = []
    for k, v in r["tests"].items():
        new = k.split("::")[-1].split("[")[0] in names
        if not full and not new and digest(k)[0] in "0123":
            continue
        covered = any(
            a[:3] == [t["path"], t["name"], t["line"]] for a in r["trace"].get(k, [])
        )
        rows.append(
            dict(
                Id=k,
                Outcome=v,
                Covered=covered,
                Changed=new,
                Failure=digest(r["failures"][k]) if v == "failed" else "",
            )
        )
    return rows


def call(key, payload):
    start = out / (key + ".start")
    (
        pin(start, digest(payload), True)
        if not start.exists()
        else check(False, "duplicate")
    )
    r = send(models[1], payload)
    pin(out / (key + ".json"), r, True)
    check(r.get("model") and not r.get("error"), "provider")
    return r


def main(x):
    if x["op"] == "plan":
        return call(
            x["key"],
            dict(
                model=models[1],
                temperature=0,
                thinking={"type": "disabled"},
                max_tokens=2048,
                system=x["system"],
                messages=[dict(role="user", content=x["data"])],
            ),
        )
    t = tasks[int(x["id"])]
    if x["op"] == "run":
        h = x["change"]
        code = None
        if h:
            check(re.fullmatch("[0-9a-f]{64}", h), "hash")
            code = read(out / (h + ".edit"))
            check(digest(code) == h, "edit")
        return dict(
            Snapshot=t["base"],
            TestTree=digest(
                [
                    t["suite"],
                    git(t, "rev-parse", t["base"] + ":" + t["suite"][0]).decode(),
                ]
            ),
            Target=digest(t),
            Change=h or "",
            Events=events(t, run(t, code)),
        )
    payload = request(t, "edit", dict(failure=t["test"]))
    payload["system"] = (
        x["guidance"]
        + "\n"
        + payload["system"]
        + " Output JSON only, without reasoning or markdown."
    )
    r = call(x["key"], payload)
    code = patch(t, "edit", r)
    if code:
        pin(out / (digest(code) + ".edit"), code, True)
    return dict(
        input=r["input"], output=r["output"], change=digest(code) if code else None
    )


if __name__ == "__main__":
    print(json.dumps(main(json.load(sys.stdin))))
