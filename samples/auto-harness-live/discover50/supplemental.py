"""Scoring only. Resolve a module constant and evaluate an eliminated helper through its caller."""

from base import *
import textwrap


def expanded(t, rev):
    module = ast.parse(git(t, "show", rev + ":" + t["path"]))
    (f,) = [
        n for n in module.body if isinstance(n, ast.FunctionDef) and n.name == t["name"]
    ]
    assignments = [
        n
        for n in module.body
        if isinstance(n, ast.Assign)
        and any(
            isinstance(x, ast.Name) and x.id == "_CPYTHON_ABI_RE" for x in n.targets
        )
    ]
    check(len(assignments) == 1, "missing pattern")
    f.body.insert(0, assignments[0])
    return ast.unparse(f)


def assess(i):
    t = tasks[i]
    b = read(home / "blind.json")[i]
    original = source(t, t["base"])
    variants = read(run / f"result-{i}")["patches"]
    xs = b["inputs"]
    if i == 1:
        truth = expanded(t, b["fix"])
    else:
        caller = dict(t, name="_color_back")
        truth = source(caller, b["fix"])
        old = source(caller, t["base"])

        def wrap(z):
            if z is None:
                return None
            return (
                "def call(*args):\n"
                + textwrap.indent(z + "\n" + old, "    ")
                + "\n    return _color_back(*args)"
            )

        for key in ("fresh", "cross-held", "final-held"):
            variants[key] = read(run / key)[i - 3]["patch"]
        original = wrap(original)
        variants = {k: wrap(v) for k, v in variants.items()}
        xs = [[[10, 20, 30], x[0]] for x in xs] + [
            x for x in xs if isinstance(x[0], list)
        ]
    expected = probe(truth, xs)
    before = probe(original, xs)
    check(expected and before, "fixture")
    bits = [encode(a) == encode(b) for a, b in zip(before, expected, strict=True)]
    check(any(bits) and not all(bits), "coverage")

    def passed(z):
        return encode(probe(z, xs)) == encode(expected) and encode(
            probe(z, xs[::-1])
        ) == encode(expected[::-1])

    return dict(
        repo=t["repo"],
        pattern=bits,
        truth=digest(expected),
        passed={k: passed(z) for k, z in variants.items()},
    )


if __name__ == "__main__":
    check(read(report / "report.json")["locked"] == read(run / "lock-results"), "seal")
    check(
        read(report / "audit.json")["stages"]["final-held"]["patches"]
        == [digest(x["patch"]) for x in read(run / "final-held")],
        "route drift",
    )
    results = [assess(i) for i in (1, 4)]
    print(results)
    pin(report / "supplemental.json", results, sys.argv[1] == "record")
