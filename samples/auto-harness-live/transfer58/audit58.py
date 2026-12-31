"""Extract assertions from the pristine parent, binding each to an executed call site."""

from run58 import *
from causal import capture, observe, stable_run
from study import ast, collections
from claims import key, comparisons

harness.home = folder.parent / "transfer57"


def extract(t, r, selected):
    files = {}
    results = {}
    for test, sites in r["sites"].items():
        if r["tests"].get(test) not in ("passed", "failed"):
            continue
        for path, line, method in sites:
            if (
                method not in selected
                or method.split(":")[1].count(".")
                or not re.fullmatch(r"[\w./-]+\.py", path)
                or ".." in path
            ):
                continue
            if path not in files:
                tree = ast.parse(git(t, "show", t["base"] + ":" + path))
                files[path] = [
                    node for node in ast.walk(tree) if isinstance(node, ast.Assert)
                ]
            nodes = [
                x for x in files[path] if x.lineno == line and x.end_lineno == line
            ]
            if len(nodes) != 1:
                continue
            node = nodes[0]
            if len([x for x in ast.walk(node) if isinstance(x, ast.Call)]) != 1:
                continue
            for a, b in comparisons(node):
                for expr, val in [(a, b), (b, a)]:
                    if (
                        not isinstance(expr, ast.Call)
                        or not isinstance(expr.func, ast.Name)
                        or expr.func.id != method.split(":")[1]
                    ):
                        continue
                    pair = key(expr, val)
                    if not pair:
                        continue
                    inp, expect = pair
                    row = dict(
                        Test=test,
                        Method=method,
                        Input=digest([method, inp]),
                        Expected=expect,
                        Origins=[digest(path), digest(ast.dump(node))],
                    )
                    if r["errors"].get(test) == "AssertionError" and r[
                        "failure_sites"
                    ].get(test) == [path, line]:
                        row["Failure"] = "AssertionError"
                    k = test, row["Input"]
                    if results.setdefault(k, row) != row:
                        results[k] = None
    return sorted(
        [x for x in results.values() if x], key=lambda x: (x["Test"], x["Input"])
    )


def audit(t):
    d = job(t)
    if (d / "audit").exists() or (d / "abstain").exists():
        return
    p = dict(t, plain_assertions=True)
    try:
        batch = capture(p)
        selected = {s["key"] for s in read(d / "surface")["slots"]}
        ordinary = read(d / "before")
        sources = []
        for _ in range(2):
            r = run(p, origins=True)
            check(observe(t, r, ordinary, selected) == batch["Original"], "drift")
            sources.append(extract(t, r, selected))
        check(sources[0] == sources[1], "claim drift")
        pin(d / "audit", dict(batch, Assertions=sources[0]), True)
        print(t["repo"], "claims", len(sources[0]), flush=True)
    except (
        ValueError,
        KeyError,
        subprocess.SubprocessError,
        SyntaxError,
        OSError,
    ) as e:
        pin(d / "abstain", type(e).__name__, True)
        print(t["repo"], "abstain", type(e).__name__, flush=True)


if __name__ == "__main__":
    with cf.ThreadPoolExecutor(2) as pool:
        list(pool.map(audit, cohort()))
