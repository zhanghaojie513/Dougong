from edit import *


def suppress(t, slot):
    node = ast.parse(slot["text"]).body[0]
    node.body = [ast.Return(ast.Constant(None))]
    raw = source(t["repo"], t["base"], slot["key"].split(":")[0])
    indent = raw[: slot["start"]].rsplit("\n", 1)[-1]
    check(not indent.strip(), "indent")
    code = textwrap.indent(
        ast.unparse(ast.fix_missing_locations(node)), indent
    ).lstrip()
    return modified(t, [slot], [dict(id=0, old=slot["text"], new=code)])


def visible(r, edges):
    active = set(edges)
    return dict(
        tests=r["tests"],
        errors=r["errors"],
        links={
            k: [e for e in rows[1] if tuple(e) in active]
            for k, rows in r["trace"].items()
            if any(tuple(e) in active for e in rows[1])
        },
    )


def measure(t):
    d = job(t)
    f = d / "probes"
    if f.exists():
        return read(f)
    start = time.monotonic()
    a = plan(t)
    edges = [tuple(e) for e in a["links"] if cross(e)]
    check(edges, "no editable edge")
    old = read(d / "before")
    forced = execute(t, origins=True) if "skipped" in old["tests"].values() else old
    vals = visible(forced, edges)
    interventions = []
    for target in list(dict.fromkeys(k for _, k in edges))[:3]:
        slot = next(s for s in a["slots"] if s["key"] == target)
        try:
            files = suppress(t, slot)
            code = next(iter(files.values()))[1].decode()
            res = execute(t, files, origins=True)
            check(res["tests"].keys() == forced["tests"].keys(), "test drift")
            interventions.append(
                dict(target=target, change=digest(code), result=visible(res, edges))
            )
        except (SyntaxError, ValueError, subprocess.SubprocessError, KeyError):
            continue
    check(visible(run(t, origins=True), edges) == vals, "rollback drift")
    result = dict(old=vals, controls=interventions, seconds=time.monotonic() - start)
    pin(f, result, True)
    return result


def handle(n):
    p = root / (n.replace("/", "--") + ".screen")
    g = read(p)
    if not g["pair"]:
        return
    t = g["pair"][0]
    try:
        obs = measure(t)
        print(t["repo"], len(obs["controls"]), len(obs["old"]["errors"]), flush=True)
    except (ValueError, KeyError, subprocess.SubprocessError, SyntaxError) as e:
        print(t["repo"], type(e).__name__, str(e)[:50], flush=True)
        pin(job(t) / "unavailable", type(e).__name__, True)


if __name__ == "__main__":
    names = read(root / "names.json") + read(root / "second.json")
    with cf.ThreadPoolExecutor(3) as pool:
        todo = names[:]
        pending = []
        while todo:
            for n in todo[:]:
                if (root / (n.replace("/", "--") + ".screen")).exists():
                    pending.append(pool.submit(handle, n))
                    todo.remove(n)
            if todo:
                time.sleep(3)
        for work in pending:
            work.result()
