"""Explore inverse calls joined by a common fixture, before the regression test."""

from bridge import *
import copy

sizes = (1, 2, 3, 15, 16, 255, 256, 257, 4096, 65535, 65536)


def equations(f):
    for node in f.body:
        if (
            isinstance(node, ast.Assert)
            and isinstance(node.test, ast.Compare)
            and len(node.test.ops) == 1
            and isinstance(node.test.ops[0], ast.Eq)
        ):
            yield node.test.left, node.test.comparators[0]


def assignments(f):
    for node in f.body:
        if isinstance(node, ast.Assign) and len(node.targets) == 1:
            yield ast.unparse(node.targets[0]), node.value


def mine(raw, passing):
    for cls in ast.parse(raw).body:
        if not isinstance(cls, ast.ClassDef):
            continue
        methods = [
            f
            for f in cls.body
            if isinstance(f, ast.FunctionDef) and (cls.name, f.name) in passing
        ]
        for writer in methods:
            if not all(isinstance(n, (ast.Assign, ast.Assert)) for n in writer.body):
                continue
            for encoded, fixture in equations(writer):
                if not isinstance(fixture, ast.Attribute) or not isinstance(
                    encoded, ast.Name
                ):
                    continue
                for field, value in assignments(writer):
                    if (
                        not isinstance(value, ast.Constant)
                        or type(value.value) not in (bytes, str)
                        or not value.value
                    ):
                        continue
                    for reader in methods:
                        if reader == writer:
                            continue
                        for obj, call in assignments(reader):
                            if (
                                not isinstance(call, ast.Call)
                                or len(call.args) != 1
                                or call.keywords
                                or ast.unparse(call.args[0]) != ast.unparse(fixture)
                            ):
                                continue
                            for decoded, expected in equations(reader):
                                if (
                                    not isinstance(decoded, ast.Attribute)
                                    or ast.unparse(decoded.value) != obj
                                    or ast.unparse(expected) != ast.unparse(value)
                                ):
                                    continue
                                if not field.endswith("." + decoded.attr):
                                    continue
                                prefix = [
                                    copy.deepcopy(n)
                                    for n in writer.body
                                    if isinstance(n, ast.Assign)
                                ]
                                for n in prefix:
                                    if (
                                        n.value.lineno == value.lineno
                                        and n.value.col_offset == value.col_offset
                                    ):
                                        n.value = ast.Name(id="sample", ctx=ast.Load())
                                body = "\n".join(ast.unparse(n) for n in prefix)
                                yield (
                                    cls.name,
                                    writer.name,
                                    reader.name,
                                ), value.value, body + f"\nassert {ast.unparse(call.func)}({encoded.id}).{decoded.attr} == sample"


def discover(t):
    p = dict(t, base=git(t, "rev-parse", t["base"] + "^").decode().strip())
    suite = p["suite"][0]
    baseline = run(p)
    passing = {
        tuple(k.split("::")[-2:]) for k, v in baseline["tests"].items() if v == "passed"
    }
    probes = {}
    for pair, seed, body in mine(git(p, "show", p["base"] + ":" + suite), passing):
        for size in sizes:
            name = "test_composed_" + str(len(probes))
            source = (
                f"def {name}():\n    sample = ({seed!r} * {size//len(seed)+1})[:{size}]\n"
                + textwrap.indent(body, "    ")
            )
            probes[name] = (pair, size, source)
    result = dict(repo=p["repo"], snapshot=p["base"], passed=len(passing), checks=[])
    if not probes:
        return result
    code = "\n".join(v[2] for v in probes.values())
    a, b = [run(p, extra_tests=code) for _ in range(2)]
    check(
        a["tests"] == b["tests"]
        and a["failures"] == b["failures"]
        and a["trace"] == b["trace"],
        "unstable",
    )
    check(
        all(a["tests"].get(k) == v for k, v in baseline["tests"].items()), "suite drift"
    )
    for name, (pair, size, _) in probes.items():
        k = suite + "::" + name
        result["checks"].append(
            dict(
                pair=pair,
                size=size,
                passed=a["tests"][k] == "passed",
                error=a["failures"].get(k, {}).get("error"),
                covered=any(
                    f[:3] == [p["path"], p["name"], p["line"]] for f in a["trace"][k]
                ),
            )
        )
    return result


if __name__ == "__main__":
    with cf.ThreadPoolExecutor(3) as pool:
        data = list(pool.map(discover, tasks))
    path = here.parents[2] / "docs/auto-harness-history/study-55"
    path.mkdir(exist_ok=True)
    pin(path / "composition.json", data, True)
    for r in data:
        print(
            r["repo"],
            len(r["checks"]),
            collections.Counter(x["error"] for x in r["checks"]),
        )
