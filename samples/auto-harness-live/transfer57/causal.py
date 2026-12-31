"""Independent intervention audit. The first experiment retains its original prompts."""

from probe import *


def observe(t, r, ordinary, selected):
    rows = []
    for k, v in sorted(r["tests"].items()):
        calls, edges, _ = r["trace"].get(k, [[], [], []])
        links = [
            e
            for e in edges
            if cross(e) and e[1] in selected and production(e[0].split(":")[0])
        ]
        rows.append(
            dict(
                Id=k,
                Outcome=v,
                Failure=r["errors"].get(k, "unclassified") if v == "failed" else "",
                Covered=bool(set(calls) & selected),
                Changed=False,
                Reactivated=ordinary["tests"].get(k) == "skipped" and v != "skipped",
                Methods=sorted(set(calls) & selected),
                Edges=links,
            )
        )
    return rows


def capture(t):
    d = job(t)
    dest = d / ("plain" if t.get("plain_assertions") else "causal")
    if dest.exists():
        return read(dest)
    ordinary = read(d / "before")
    if t.get("plain_assertions"):
        check(run(t)["tests"] == ordinary["tests"], "assertion mode changed outcomes")
    a, b = stable(t, origins=True)
    slots = read(d / "surface")["slots"]
    index = {s["key"]: s for s in slots}
    selected = set(index)
    errors = [
        k
        for k, s in a["tests"].items()
        if s == "failed"
        and a["errors"].get(k) == "AssertionError"
        and ordinary["tests"].get(k) == "skipped"
    ]
    targets = list(
        dict.fromkeys(
            [
                s["key"]
                for s in slots
                if any(s["key"] in a["trace"][k][0] for k in errors)
            ]
            + [e[1] for e in read(d / "surface")["links"] if cross(e)]
        )
    )[:5]
    old = observe(t, a, ordinary, selected)
    check(old == observe(t, b, ordinary, selected), "reproduction")
    controls = []
    for key in targets:
        try:
            files = suppress(t, index[key])
            u, v = stable_run(t, files)
            x = observe(t, u, ordinary, selected)
            y = observe(t, v, ordinary, selected)
            check(x == y and u["tests"].keys() == a["tests"].keys(), "intervention")
            controls.append(dict(Method=key, First=x, Second=y))
        except (ValueError, KeyError, SyntaxError, subprocess.SubprocessError):
            continue
    restored = observe(t, run(t, origins=True), ordinary, selected)
    check(old == restored, "restore")
    result = dict(
        Snapshot=t["base"], Original=old, Restored=restored, Controls=controls
    )
    pin(dest, result, True)
    print(t["repo"], len(controls), len(errors), flush=True)
    return result


def stable_run(t, files):
    return [run(t, replacements=files, origins=True) for _ in range(2)]


if __name__ == "__main__":
    with cf.ThreadPoolExecutor(3) as pool:
        list(pool.map(capture, read(folder / "tasks.json")))
