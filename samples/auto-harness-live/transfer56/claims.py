"""Offline parent-only assertion audit. Do not infer an expected value from current output."""

from exact import *


def comparisons(tree):
    for n in ast.walk(tree):
        if isinstance(n, ast.Assert):
            e = n.test
            if (
                isinstance(e, ast.Compare)
                and len(e.ops) == 1
                and isinstance(e.ops[0], (ast.Eq, ast.Is))
            ):
                yield e.left, e.comparators[0]
        elif (
            isinstance(n, ast.Call)
            and isinstance(n.func, ast.Attribute)
            and n.func.attr in ("assertEqual", "assertEquals", "assertIs")
            and len(n.args) >= 2
        ):
            yield n.args[0], n.args[1]


def key(expr, value):
    if not isinstance(expr, ast.Call) or any(k.arg is None for k in expr.keywords):
        return
    try:
        args = [ast.literal_eval(v) for v in expr.args]
        kwargs = [(v.arg, ast.literal_eval(v.value)) for v in expr.keywords]
        expected = ast.literal_eval(value)
    except (ValueError, SyntaxError):
        return
    if any(
        type(x) not in (type(None), str, int, bool, bytes, float)
        for x in [*args, *[v for _, v in kwargs], expected]
    ):
        return
    return digest(repr((ast.unparse(expr.func), args, kwargs))), digest(repr(expected))


def claims(t, old):
    suite = t["suite"][0]
    tree = ast.parse(git(t, "show", t["base"] + ":" + suite))
    result = {}
    methods = collections.defaultdict(list)
    for f in ast.walk(tree):
        if isinstance(f, ast.FunctionDef):
            methods[f.name].append(f)
    for k, locations in old["calls"].items():
        name = k.split("::")[-1].split("[")[0]
        if old["tests"].get(k) != "passed" or len(methods[name]) != 1:
            continue
        for a, b in comparisons(methods[name][0]):
            for expr, expected in ((a, b), (b, a)):
                pair = key(expr, expected)
                if not pair or suite + ":" + str(expr.lineno) not in locations:
                    continue
                if (
                    getattr(expr.func, "id", getattr(expr.func, "attr", None))
                    != t["name"]
                ):
                    continue
                # Without an observable receiver the inputs are not equivalent across tests.
                if not isinstance(expr.func, ast.Name):
                    continue
                i, e = pair
                record = dict(
                    Test=k,
                    Input=i,
                    Expected=e,
                    Origins=[digest(suite), digest(ast.dump(expr))],
                )
                if result.setdefault((k, i), record) != record:
                    result[k, i] = None
    return [v for v in result.values() if v]


def inspect_claims(t):
    old = read(run_dir(t) / "old")
    first = claims(t, old)
    second = claims(t, simplify(exact(t))) if first else []
    return dict(repo=t["repo"], first=first, second=second)


if __name__ == "__main__":
    with cf.ThreadPoolExecutor(3) as pool:
        data = list(
            pool.map(
                inspect_claims,
                read(folder / "tasks.json") + read(folder / "additional.json"),
            )
        )
    pin(root / "claims", data, True)
    print([(r["repo"], len(r["first"])) for r in data if r["first"]])
