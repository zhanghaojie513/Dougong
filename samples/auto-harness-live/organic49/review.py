"""Reconstruct the public examples directly from git, without any model or private prompt."""

from extend import search
from verify import *
from finite import unique_verified


def pairs(meta):
    h, obj = load(meta["repo"], meta["commit"], meta["path"])
    check(h == meta["blob"], "snapshot")
    if "base" in meta:
        base = load(meta["repo"], meta["commit"], meta["base"])[1]
        src = dict(flatten(base))
        for k, y in flatten(obj):
            if k in src:
                yield src[k], y, dict(key=list(k))
    elif meta["path"].endswith(".po"):
        for e in obj:
            if not (e.obsolete or e.fuzzy or e.msgid_plural):
                yield e.msgid, e.msgstr, dict(context=e.msgctxt)
    else:
        for x, y in obj["translations"].items():
            if isinstance(y, str):
                yield x, y, dict(key=["translations", x])


def replay(meta):
    double = meta.get("double", False)
    found = []
    control = False
    for x, y, attrs in pairs(meta):
        a, b = norm(x, double), norm(y, double)
        if not control and a != b and style(a) and style(b) and not fault(a, b):
            check(not accepts(dict(source=a, before=b), b), "accepted healthy input")
            control = True
        if sha(enc(a)) == meta["sourceHash"] and sha(enc(b)) == meta["beforeHash"]:
            found.append({**meta, **attrs, "source": a, "before": b})
    check(found, "missing input")
    r = found[0]
    inspect(r)
    z = search(r)
    valid = materialize(r, z)
    if valid:
        check(not accepts(r, z + "!"), "literal mutation")
        check(not accepts(r, field.sub("", z, count=1)), "deletion")
    return valid, control


def meter(calls):
    return dict(
        attempts=len(calls),
        knownTokens=sum(
            c["input"] + c["output"] for c in calls if "input" in c and "output" in c
        ),
        unknown=sum("input" not in c or "output" not in c for c in calls),
        secondsSum=round(sum(c["seconds"] for c in calls), 3),
    )


def review():
    main = read(output / "report.json")
    ext = read(output / "extension.json")
    tasks = main["manifest"] + ext["results"]
    check(len({m["sourceHash"] for m in tasks}) == len(tasks), "source reuse")
    controls = set()
    for m, result in zip(tasks, main["results"] + ext["results"], strict=True):
        ok, control = replay(m)
        check(
            ok == result.get("baseline", result.get("learn", result.get("search"))),
            "search disagreement",
        )
        if control:
            controls.add((m["repo"], m["path"]))
    calls = main["calls"] + ext["calls"]
    summaries = {}
    for wave in range(1, 6):
        ids = [i for i, m in enumerate(main["manifest"]) if m["wave"] == wave]
        rows = [main["results"][i] for i in ids]
        summaries[wave] = dict(
            count=len(ids),
            passed={
                k: sum(r[k] for r in rows)
                for k in rows[0]
                if k not in ("local", "index")
            },
            hits=list(map(sum, zip(*(r.get("local", []) for r in rows)))),
            usage={
                arm: meter(
                    [
                        c
                        for c in main["calls"]
                        if c["index"] in ids and c["arm"].startswith(arm)
                    ]
                )
                for arm in (["learn"] if wave <= 3 else ["direct", "fallback"])
            },
        )
    summaries[6] = dict(
        count=len(ext["results"]),
        passed={
            k: sum(r[k] for r in ext["results"])
            for k in ("direct", "local", "search", "routed")
        },
        usage=meter(ext["calls"]),
    )
    summary = dict(
        waves=summaries,
        controls=len(controls),
        total=meter(calls),
        truncations=sum(c.get("stop") == "max_tokens" for c in calls),
    )
    print(json.dumps(summary, indent=2))
    pin(output / "summary.json", summary, "--record" in sys.argv)


if __name__ == "__main__":
    review()
