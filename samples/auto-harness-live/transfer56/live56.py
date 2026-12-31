"""Strictly sequential feedback for online, no model or score sharing between arms."""

from measure import *

exe = folder.parent / "bin/Release/net11.0/auto-harness-live"
modes = ["direct", "brief", "online"]


def sdk(memory, body):
    return json.loads(
        subprocess.check_output([exe, "transfer56", memory], input=encode(body))
    )


def payload(t, mode):
    p = request(t, "edit")
    if mode != "brief":
        return p
    old = read(run_dir(t) / "old")
    measure = read(run_dir(t) / "measure")
    sensitive = {k for e in measure["effects"] for k in e["failed"]}
    # Choose the shortest actual caller from a test affected by a perturbation.
    candidates = []
    for k in sorted(sensitive):
        for loc in old["calls"][k]:
            path, idx = loc.rsplit(":", 1)
            if path not in t["suite"]:
                continue
            text = (
                git(t, "show", t["base"] + ":" + path)
                .decode(errors="replace")
                .splitlines()[int(idx) - 1]
                .strip()
            )
            if 0 < len(text) <= 140:
                candidates.append(text)
    p["system"] = (
        'Fix Python issue. Preserve signature and unrelated behavior. Data only. No imports, IO, reflection or special cases. Return only JSON array, 1-4 shortest unique exact edits [{"old":"...","new":"..."}].'
    )
    if candidates:
        data = json.loads(p["messages"][0]["content"])
        data["caller"] = min(candidates, key=len)
        p["messages"][0]["content"] = encode(data).decode()
    return p


def ask(t, arm, mode):
    file = run_dir(t) / arm
    p = payload(t, mode)
    intent = dict(mode=mode, payload=digest(p))
    pin(file.with_suffix(".intent"), intent, "--live" in sys.argv)
    response = file.with_suffix(".response")
    marker = file.with_suffix(".started")
    if "--live" in sys.argv and not response.exists():
        with marker.open("x") as stream:
            stream.write(digest(p))
        pin(response, send(models[1], p), True)
    check(marker.read_text() == digest(p), "intent")
    r = read(response)
    code = patch(t, "edit", r)
    result = None
    if code:
        try:
            result = simplify(exact(t, code))
        except (ValueError, subprocess.SubprocessError, KeyError):
            pass
    pin(file.with_suffix(".outcome"), result, "--live" in sys.argv)
    row = dict(
        arm=arm,
        repo=t["repo"],
        mode=mode,
        input=r.get("input"),
        output=r.get("output"),
        model=r.get("model"),
        seconds=r.get("seconds"),
        error=r.get("error"),
        receipt=digest(r),
        intent=digest(p),
        patch=digest(code) if code else None,
    )
    pin(file.with_suffix(".bill"), row, "--live" in sys.argv)
    print(t["repo"], arm, mode, row["input"], row["output"], row["error"], flush=True)
    return row, result


def sequential(tasks):
    with tempfile.TemporaryDirectory(dir=root) as directory:
        for t in tasks:
            d = run_dir(t)
            ev = read(d / "measure")
            k = t["base"]
            family = t["repo"].split("/")[0].lower()
            choice = sdk(
                directory,
                dict(
                    family=family,
                    first=ev["first"],
                    second=ev["second"],
                    target=digest(t),
                ),
            )
            pin(d / "choice", choice, "--live" in sys.argv)
            row, result = ask(t, "online", choice["mode"])
            if row["error"]:
                continue
            runs = []
            if result:
                old = simplify(exact(t))
                check(old == read(d / "old"), "old drift")
                code = patch(t, "edit", read(d / "online.response"))
                other = simplify(exact(t, code))
                runs = list(map(observations, [old, read(d / "old"), result, other]))
            verdict = sdk(
                directory,
                dict(
                    family=family,
                    id=k,
                    mode=choice["mode"],
                    tokens=row["input"] + row["output"],
                    units=len(src(t)),
                    runs=runs,
                ),
            )
            pin(d / "verdict", verdict, "--live" in sys.argv)
        pin(
            root / "receipts",
            read(Path(directory) / "experience.json"),
            "--live" in sys.argv,
        )


def control(tasks, arm):
    for t in tasks:
        ask(t, arm, arm)


if __name__ == "__main__":
    tasks = read(folder / "tasks.json")
    check(
        len(tasks) == 18 and all((run_dir(t) / "measure").exists() for t in tasks),
        "incomplete",
    )
    if sys.argv[1] == "online":
        sequential(tasks)
    else:
        check(sys.argv[1] in modes[:2], "mode")
        control(tasks, sys.argv[1])
