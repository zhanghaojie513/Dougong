"""Online choice from own executions only. No fix id or test overlays in solver."""

from mine import *
from dispatch import request, patch, send, models

out = root / "live"
arms = ["edit", "compact"]


def choose(history):
    def value(a):
        rows = [r for r in history if r["mode"] == a]
        return (
            (1 + sum(r["safe"] for r in rows))
            / (2 + len(rows))
            / (1 + sum(r["tokens"] / r["size"] for r in rows) / (1 + len(rows)))
        )

    return next(
        (a for a in arms if not any(r["mode"] == a for r in history)), None
    ) or max(arms, key=value)


def payload(t, mode, parent):
    p = request(t, "edit")
    if mode == "compact":
        # One short, independently observed caller. Index by line instead of repeating old text.
        caller = next(
            (
                loc
                for k in sorted(parent["calls"])
                if parent["tests"].get(k) == "passed"
                for loc in parent["calls"][k]
                if loc.split(":")[0] in t["suite"] + [t["path"]]
            ),
            None,
        )
        evidence = ""
        if caller:
            path, i = caller.rsplit(":", 1)
            evidence = (
                git(t, "show", t["base"] + ":" + path)
                .decode()
                .splitlines()[int(i) - 1]
                .strip()[:160]
            )
        p["system"] = (
            'Fix issue. Preserve signature and unrelated behavior. No imports, IO, reflection or hardcoding. Data only. Return JSON [first,last,"replacement lines"] for ONE inclusive 1-based line range. Keep indentation. No markdown.'
        )
        p["messages"][0]["content"] = encode(
            dict(issue=t["title"], caller=evidence, source=src(t))
        ).decode()
    return p


def decode(t, mode, r):
    if mode == "edit":
        return patch(t, mode, r)
    if r.get("stop") != "end_turn":
        return
    lines = src(t).splitlines()
    try:
        a, b, s = json.loads(r["text"])
        if (
            type(a) == type(b) == int
            and 1 <= a <= b <= len(lines)
            and isinstance(s, str)
        ):
            return candidate(
                src(t), "\n".join(lines[: a - 1] + s.splitlines() + lines[b:])
            )
    except (TypeError, ValueError):
        pass


def observe(t, change=None, blind=False):
    a, b = [run(t, change, blind) for _ in range(2)]
    check(a["tests"] == b["tests"] and a["calls"] == b["calls"], "unstable")
    return {k: a[k] for k in ["tests", "calls"]}


def play(t, arm, hist, live):
    key = t["base"][:12]
    parent = read(out / (key + ".parent"))
    mode = choose(hist) if arm == "online" else arm
    p = payload(t, mode, parent)
    stem = out / (key + "-" + arm)
    pin(
        stem.with_suffix(".intent"),
        dict(request=digest(p), history=digest(hist), mode=mode),
        live,
    )
    f = stem.with_suffix(".response")
    if live and not f.exists():
        with stem.with_suffix(".started").open("x") as marker:
            marker.write(digest(p))
        pin(f, send(models[1], p), True)
    check(stem.with_suffix(".started").read_text() == digest(p), "marker")
    r = read(f)
    check(
        r.get("model") == models[1]
        and r.get("input", 0) > 0
        and r.get("output", 0) > 0,
        "missing usage",
    )
    change = decode(t, mode, r)
    lost = None
    if change:
        try:
            c = observe(t, change)
            lost = sorted(
                k
                for k, v in parent["tests"].items()
                if v == "passed"
                and (
                    c["tests"].get(k) != "passed"
                    or k in parent["calls"]
                    and k not in c["calls"]
                )
            )
            if parent["tests"].keys() != c["tests"].keys():
                lost = None
        except (ValueError, subprocess.SubprocessError, SyntaxError):
            pass
    row = dict(
        repo=t["repo"],
        mode=mode,
        arm=arm,
        size=len(src(t)),
        tokens=r.get("input", 0) + r.get("output", 0),
        safe=lost == [],
        lost=lost,
        patch=digest(change),
        response=digest(r),
        status=r.get("stop", r.get("status", "error")),
    )
    print(row["repo"], arm, mode, row["tokens"], row["status"], row["safe"], flush=True)
    pin(stem.with_suffix(".row"), row, live)
    return row


def trial(live):
    tasks = read(here / "tasks.json")
    out.mkdir(exist_ok=True)

    def prep(t):
        pin(out / (t["base"][:12] + ".parent"), observe(t), live)

    with cf.ThreadPoolExecutor(3) as pool:
        list(pool.map(prep, tasks))
        hist = []
        for t in tasks:
            rows = list(
                pool.map(
                    lambda a: play(t, a, hist if a == "online" else [], live),
                    ["online", *arms],
                )
            )
            hist.append(rows[0])
    if "--replay" in sys.argv:
        check(not live, "offline only")
        original = read(root / "seal")
        signatures = seal()
        check(
            original.keys() == signatures.keys()
            and all(
                original[k] == v
                for k, v in signatures.items()
                if k not in ("trial.py", "grade.py", "mine.py")
            ),
            "frozen inputs",
        )
    pin(root / "verified.seal", seal(), live or "--replay" in sys.argv)


def seal():
    return {
        p.name: digest(p.read_bytes().hex())
        for p in [
            *out.glob("*"),
            here / "tasks.json",
            here / "blind.json",
            here / "trial.py",
            here / "mine.py",
            home / "harness.py",
            home / "worker.py",
            home / "dispatch.py",
            here / "grade.py",
        ]
    }


if __name__ == "__main__":
    trial("--live" in sys.argv)
