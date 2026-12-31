from apps import *
import study, harness, edit
from curate import candidates
from edit import job, plan, run, graph, cross, production, check, pin, git, read, time

study.root = harness.root = root


def entry(t):
    paths = git(t, "ls-tree", "-r", "--name-only", t["base"]).decode().splitlines()
    for f in ["pyproject.toml", "setup.cfg", "setup.py"]:
        if f in paths:
            s = git(t, "show", t["base"] + ":" + f).decode(errors="replace")
            if re.search(
                r"\[(?:project|tool.poetry)\.(?:gui-)?scripts\]|console_scripts|gui_scripts",
                s,
            ):
                return f
    return next(
        (
            p
            for p in paths
            if not re.search(r"(^|/)(tests?|examples?|docs?|benchmarks?)/", p)
            and re.fullmatch(r"(?:src/)?[\w.-]+/__main__.py|manage.py", p)
        ),
        None,
    )


def screen(n, recover=False):
    key = n.replace("/", "--")
    out = root / (
        key + (".early" if recover == "early" else ".retry" if recover else ".screen")
    )
    if out.exists():
        return
    log = []

    def finish(reason, pair=None):
        pin(out, dict(repo=n, log=log, reason=reason, pair=pair), True)
        if pair:
            print(n, flush=True)

    try:
        if not (root / "repos" / key / ".git/HEAD").exists():
            return finish("unavailable")
        if not entry(dict(repo=n, base="HEAD")):
            return finish("no application entry")
        sizes = git(dict(repo=n), "ls-tree", "-rl", "HEAD")
        if (
            len(sizes) > 1000000
            or sum(
                int(s.split()[3]) for s in sizes.splitlines() if s.split()[3].isdigit()
            )
            > 50000000
        ):
            return finish("size")
        for t, b in [x for x in candidates(n) if filter_scope(x[0]["title"])][:10]:
            try:
                t["entry"] = entry(t)
                check(t["entry"], "entry")
                if recover:
                    t.update(expanded=recover != "early", partial=True)
                a = run(t)
                if not recover:
                    check("failed" not in a["tests"].values(), "old failures")
                check(
                    any(
                        cross(e) and all(production(k.split(":")[0]) for k in e)
                        for e in graph(a)[1]
                    ),
                    "no edge",
                )
                overlay = dict(t, **b)
                r = run(overlay, blind=True)
                targets = sorted(
                    k
                    for k, v in r["tests"].items()
                    if v == "failed"
                    and a["tests"].get(k) != "failed"
                    and r["trace"].get(k, [[]])[0]
                )
                check(targets, "no reproduction")
                old = run(t)
                check(
                    old["errors"] == a["errors"]
                    and old["tests"] == a["tests"]
                    and graph(old) == graph(a),
                    "unstable",
                )
                z = run(overlay, blind=True)
                check(
                    z["tests"] == r["tests"] and z["errors"] == r["errors"],
                    "grading drift",
                )
                d = job(t)
                if recover and (d / "before").exists():
                    check(read(d / "before") == a, "dependency drift")
                pin(d / "before", a, True)
                surface = plan(t)
                # Generic lexer tokens are common in text-processing applications.
                body = str(surface["slots"])
                scope = filter_scope(body)
                if recover and not re.search(
                    r"(access|session|refresh|secret|api|bearer|web)[_ -]*token",
                    body,
                    re.I,
                ):
                    scope = filter_scope(re.sub("token", "", body, flags=re.I))
                check(any(cross(e) for e in surface["links"]) and scope, "surface")
                pin(d / "surface", surface, True)
                return finish("eligible", [t, dict(b, targets=targets, base=t["base"])])
            except (
                ValueError,
                KeyError,
                subprocess.SubprocessError,
                SyntaxError,
                OSError,
                IndexError,
            ) as ex:
                log.append(
                    [
                        t["base"],
                        str(ex)[:32] if type(ex) == ValueError else type(ex).__name__,
                    ]
                )
        finish("no match")
    except (ValueError, subprocess.SubprocessError):
        finish("git error")


if __name__ == "__main__":
    todo = read(root / (sys.argv[1] + ".json"))
    with cf.ThreadPoolExecutor(4) as pool:
        futures = []
        while todo:
            for n in todo[:]:
                if (root / (n.replace("/", "--") + ".ready")).exists():
                    futures.append(pool.submit(screen, n))
                    todo.remove(n)
            if todo:
                time.sleep(2)
        for f in futures:
            f.result()
