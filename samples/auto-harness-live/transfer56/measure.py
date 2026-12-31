"""Pre-generation measurements, no later versions, blind tasks or model calls."""

from exact import *
import copy


def changes(t):
    original = src(t)
    f = ast.parse(original).body[0]
    blank = copy.deepcopy(f)
    blank.body = [ast.Return(ast.Constant(None))]
    conditional = copy.deepcopy(f)
    for n in ast.walk(conditional):
        if isinstance(n, (ast.If, ast.IfExp)):
            n.test = ast.UnaryOp(ast.Not(), n.test)
    for n in (blank, conditional):
        code = candidate(original, ast.unparse(ast.fix_missing_locations(n)))
        if code:
            yield code


def assertions(t, old):
    result = []
    suite = t["suite"][0]
    source = git(t, "show", t["base"] + ":" + suite)
    table = ast.parse(source)
    functions = collections.defaultdict(list)
    for n in ast.walk(table):
        if isinstance(n, ast.FunctionDef):
            functions[n.name].append(n)
    for key, sites in old["calls"].items():
        name = key.split("::")[-1].split("[")[0]
        if (
            old["tests"].get(key) != "passed"
            or len(functions[name]) != 1
            or len(sites) != 1
        ):
            continue
        f = functions[name][0]
        if f.args.args and [a.arg for a in f.args.args] != ["self"]:
            continue
        for stmt in ast.walk(f):
            if not isinstance(stmt, ast.Assert):
                continue
            c = stmt.test
            if (
                not isinstance(c, ast.Compare)
                or len(c.ops) != 1
                or not isinstance(c.ops[0], ast.Eq)
            ):
                continue
            call = c.left
            if (
                not isinstance(call, ast.Call)
                or not isinstance(call.func, ast.Name)
                or call.func.id != t["name"]
                or call.keywords
            ):
                continue
            if sites != [suite + ":" + str(call.lineno)]:
                continue
            try:
                args = [ast.literal_eval(v) for v in call.args]
                expected = ast.literal_eval(c.comparators[0])
                if not all(
                    type(a) in (int, str, bool, type(None), bytes)
                    for a in args + [expected]
                ):
                    continue
            except (ValueError, SyntaxError):
                continue
            # No credit for correlated assertions in the same test file.
            result.append(
                dict(
                    Test=key,
                    Input=digest(repr(args)),
                    Expected=digest(repr(expected)),
                    Origins=[digest(suite), digest(ast.dump(stmt))],
                )
            )
    return result


def measure(t):
    path = run_dir(t) / "measure"
    if path.exists():
        return read(path)
    old = read(run_dir(t) / "old")
    start = time.monotonic()
    check(simplify(exact(t)) == old, "baseline")
    effects = []
    for code in changes(t):
        try:
            r = exact(t, code)
            if r["tests"].keys() != old["tests"].keys():
                continue
            failed = [
                k
                for k in old["calls"]
                if old["tests"][k] == "passed"
                and r["tests"][k] == "failed"
                and k in r["calls"]
            ]
            effects.append(dict(change=digest(code), failed=sorted(failed)))
        except (ValueError, subprocess.SubprocessError, KeyError):
            continue
    old2 = simplify(exact(t))
    check(old2 == old, "revert")
    a, b = assertions(t, old), assertions(t, old2)
    check(a == b, "assertion drift")
    result = dict(effects=effects, first=a, second=b, seconds=time.monotonic() - start)
    pin(path, result, True)
    return result


if __name__ == "__main__":
    with cf.ThreadPoolExecutor(3) as pool:
        list(pool.map(measure, read(folder / "tasks.json")))
