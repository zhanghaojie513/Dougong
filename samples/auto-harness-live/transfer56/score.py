"""Score only after all arms, choices and usage have been frozen."""

from live56 import *


def ledger():
    return read(root / "receipts") + read(root / "additional.receipts")


report = folder.parents[2] / "docs/auto-harness-history/study-56"


def seal(tasks):
    history = ledger()
    files = [
        root / "receipts",
        root / "additional.receipts",
        root / "blind",
        root / "additional.blind",
        folder / "tasks.json",
        folder / "additional.json",
        root / "claims",
    ]
    for t in tasks:
        d = run_dir(t)
        files.extend(d / name for name in ["old", "measure", "choice"])
        for arm in modes:
            files.extend(
                d / (arm + "." + name)
                for name in ["intent", "started", "response", "bill", "outcome"]
            )
        if not read(d / "online.bill")["error"]:
            files.append(d / "verdict")
    check(
        {p.stem for t in tasks for p in run_dir(t).glob("*.started")} == set(modes),
        "requests",
    )
    check(
        len(history)
        == sum(not read(run_dir(t) / "online.bill")["error"] for t in tasks),
        "ledger",
    )
    key = {
        str(p.relative_to(folder.parents[2])): digest(p.read_bytes().hex())
        for p in files
    }
    pin(root / "frozen.json", key, True)
    return digest(key)


def retained(old, r):
    return (
        r is not None
        and old["tests"].keys() == r["tests"].keys()
        and old["calls"].keys() == r["calls"].keys()
        and all(v == r["tests"][k] for k, v in old["tests"].items())
    )


def grade(pair):
    t, b = pair
    d = run_dir(t)
    check(b["base"] == t["base"], "base")
    task = dict(t, **b)
    old = read(d / "old")
    base = exact(task, blind=True)
    targets = set(b["targets"])
    reached = targets.intersection(base["calls"])
    check(
        reached and all(base["tests"].get(k) == "failed" for k in targets),
        "no regression",
    )
    required = targets | {k for k, v in base["tests"].items() if v == "passed"}
    covered = {k for k in old["calls"] if old["tests"].get(k) == "passed"}
    ev = read(d / "measure")
    sensitive = {k for e in ev["effects"] for k in e["failed"]}
    # Only same-ID transitions count as observable disagreements, not renamed or removed tests.
    overlap = covered & base["tests"].keys()
    flipped = overlap & targets
    choice = read(d / "choice")
    rows = []
    for arm in modes:
        bill = read(d / (arm + ".bill"))
        r = read(d / (arm + ".response"))
        mode = choice["mode"] if arm == "online" else arm
        text = payload(t, mode)
        check(
            mode == bill["mode"]
            and digest(text) == bill["intent"] == (d / (arm + ".started")).read_text(),
            "mode",
        )
        check(
            bill["receipt"] == digest(r)
            and all(
                r.get(k) == bill[k]
                for k in ("model", "input", "output", "error", "seconds")
            ),
            "receipt",
        )
        check(bill["error"] or r["model"] == models[1], "model")
        code = patch(t, "edit", r)
        check(bill["patch"] == (digest(code) if code else None), "edit")
        local = read(d / (arm + ".outcome"))
        lost = {
            k
            for k in covered
            if local and (k not in local["calls"] or local["tests"].get(k) != "passed")
        }
        ok = False
        failure = None
        if code:
            try:
                new = exact(task, code, blind=True)
                ok = (
                    base["tests"].keys() == new["tests"].keys()
                    and reached <= new["calls"].keys()
                    and all(new["tests"].get(k) == "passed" for k in required)
                )
            except (ValueError, KeyError, subprocess.SubprocessError) as e:
                failure = type(e).__name__
        safe = retained(old, local)
        if arm == "online" and not bill["error"]:
            state = read(d / "verdict")["state"]
            check((state == "Preserved") == safe, "verdict")
        rows.append(
            dict(
                bill,
                valid=bool(local),
                lost=len(lost),
                lostSensitive=len(lost & sensitive),
                retained=safe,
                blind=ok,
                success=safe and ok,
                executionError=failure,
            )
        )
    print(t["repo"], [(x["arm"], x["success"]) for x in rows], flush=True)
    return dict(
        base=t["base"],
        repo=t["repo"],
        tests=len(old["tests"]),
        covered=len(covered),
        sensitive=len(sensitive),
        changes=len(ev["effects"]),
        measurementSeconds=ev["seconds"],
        overlap=len(overlap),
        flipped=len(flipped),
        sensitiveFlips=len(sensitive & flipped),
        targets=len(targets),
        reached=len(reached),
        choice=choice,
        rows=rows,
    )


if __name__ == "__main__":
    tasks = read(folder / "tasks.json") + read(folder / "additional.json")
    frozen = seal(tasks)
    report.mkdir(exist_ok=True)
    with cf.ThreadPoolExecutor(4) as pool:
        results = list(
            pool.map(
                grade,
                zip(
                    tasks,
                    read(root / "blind") + read(root / "additional.blind"),
                    strict=True,
                ),
            )
        )
    check(seal(tasks) == frozen, "post-score writes")
    pin(
        report / "results.json",
        dict(frozen=frozen, results=results, ledger=ledger()),
        True,
    )
