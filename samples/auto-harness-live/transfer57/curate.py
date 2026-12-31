"""Filter on reproducibility only. No later implementation or localization hints enter a job."""

from study import *


def candidates(n):
    log = git(
        dict(repo=n), "log", "-300", "--no-merges", "--format=@@%H %P %s", "--name-only"
    ).decode(errors="replace")
    for e in log.split("@@")[1:]:
        if not re.match(r"[a-f0-9]{40} [a-f0-9]{40} ", e):
            continue
        top, *paths = e.splitlines()
        commit, base, title = top.split(" ", 2)
        if (
            not re.search(r"\b(fix|bug|correct|wrong|handle|invalid|fail)", title, re.I)
            or excluded.search(e)
            or re.search(
                "typo|typing|lint|pre-commit|docstring|ruff|flake|mypy|workflow|release|type hint|^test|^doc|slow|regex|zip bomb|hang",
                title,
                re.I,
            )
        ):
            continue
        py = [p for p in paths if p.endswith(".py")]
        tests = [
            p
            for p in py
            if re.fullmatch(r"[\w./-]+", p)
            and re.match(r"test.*|.*_test.py$", Path(p).name)
        ]
        if not tests or len(tests) == len(py) or len(tests) > 5:
            continue
        yield dict(
            repo=n,
            base=base,
            title=title,
            suite=[],
            path="snapshot.py",
            name="snapshot",
            line=1,
        ), dict(fix=commit, tests=tests)


def screen(n):
    key = n.replace("/", "--")
    f = root / (key + ".screen")
    if f.exists():
        return
    log = []

    def finish(reason, pair=None):
        pin(f, dict(repo=n, log=log, reason=reason, pair=pair), True)
        if pair:
            print("ready", n, flush=True)

    if not (root / "repos" / key / ".git/HEAD").exists():
        return finish("unavailable")
    try:
        sizes = git(dict(repo=n), "ls-tree", "-rl", "HEAD")
        if (
            len(sizes) > 850000
            or sum(
                int(s.split()[3]) for s in sizes.splitlines() if s.split()[3].isdigit()
            )
            > 45000000
        ):
            return finish("size")
        for t, b in list(candidates(n))[:5]:
            try:
                a = run(t)
                check("failed" not in a["tests"].values(), "original failure")
                count, links = graph(a)
                check(
                    any(
                        cross(x) and all(production(k.split(":")[0]) for k in x)
                        for x in links
                    ),
                    "no cross-file calls",
                )
                overlay = dict(t, **b)
                new = run(overlay, blind=True)
                targets = [
                    k
                    for k, s in new["tests"].items()
                    if s == "failed" and new["trace"].get(k, [[]])[0]
                ]
                check(targets, "no regression")
                old = run(t)
                check(a["tests"] == old["tests"] and graph(a) == graph(old), "unstable")
                again = run(overlay, blind=True)
                check(
                    new["tests"] == again["tests"] and new["errors"] == again["errors"],
                    "unstable grading",
                )
                pin(job(t) / "before", a, True)
                pin(job(t) / "repeat", old, True)
                return finish(
                    "eligible", [t, dict(b, base=t["base"], targets=sorted(targets))]
                )
            except (
                ValueError,
                KeyError,
                subprocess.SubprocessError,
                SyntaxError,
                IndexError,
                OSError,
            ) as ex:
                log.append(
                    [
                        t["base"],
                        str(ex)[:36] if type(ex) == ValueError else type(ex).__name__,
                    ]
                )
        return finish("no match")
    except subprocess.SubprocessError:
        return finish("git error")


if __name__ == "__main__":
    names = read(root / "names.json")
    with cf.ThreadPoolExecutor(5) as pool:
        pending = []
        todo = names[:]
        while todo:
            for n in todo[:]:
                if (root / (n.replace("/", "--") + ".fetched")).exists():
                    pending.append(pool.submit(screen, n))
                    todo.remove(n)
            if todo:
                time.sleep(2)
        for work in pending:
            work.result()
