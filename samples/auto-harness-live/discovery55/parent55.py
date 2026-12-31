"""Exploratory paired calls. Only pre-test code and the first mined relation enter generation."""

from compose import *

report = here.parents[2] / "docs/auto-harness-history/study-55"
folder = root / "parent"
folder.mkdir(exist_ok=True)


def dispatch(key, payload):
    path = folder / (key + ".json")
    intent = folder / (key + ".start")
    if not path.exists():
        check(not intent.exists() and "--live" in sys.argv, "not dispatched")
        pin(intent, digest(payload), True)
        pin(path, send(models[1], payload), True)
    pin(intent, digest(payload), False)
    r = read(path)
    check(r.get("model") == models[1], "model")
    return r


def evaluate(t, item):
    p = dict(t, base=item["snapshot"], title="Repair the failing round trip.")
    del p["test"]
    old = run(p)
    passing = {
        tuple(k.split("::")[-2:]) for k, v in old["tests"].items() if v == "passed"
    }
    suite = p["suite"][0]
    pair, seed, body = next(mine(git(p, "show", p["base"] + ":" + suite), passing))
    seen = [r for r in item["checks"] if tuple(r["pair"]) == pair and r["covered"]]
    good = [x["size"] for x in seen if x["passed"]]
    bad = [x["size"] for x in seen if not x["passed"]]
    check(len(good) >= 2 and bad, "ambiguous")

    # Select direct callees exclusive to the reader from the earlier revision.
    def calls(method):
        return old["trace"]["::".join([suite, pair[0], method])]

    writer = calls(pair[1])
    context = []
    for path, name, line, direct in calls(pair[2]):
        if not direct or [path, name, line, direct] in writer:
            continue
        tree = ast.parse(git(p, "show", p["base"] + ":" + path))
        for f in ast.walk(tree):
            if (
                isinstance(f, ast.FunctionDef)
                and f.name == name
                and line in [f.lineno, *[n.lineno for n in f.decorator_list]]
            ):
                segment = src(dict(p, path=path, name=name, line=f.lineno))
                if len(segment) <= 1800:
                    context.append(segment)
    # Freeze all responses before executing either patch or loading the new test.
    answers = {}
    trace = dict(path=body, passing=good, first_failure=min(bad))
    for rep in range(3):
        for arm, ctx in [
            ("direct", None),
            ("trace", trace),
            ("inverse", dict(trace, reader=context[:2])),
        ]:
            key = arm + (str(rep + 1) if rep else "")
            answers[key] = dispatch(p["base"] + "-" + key, request(p, "edit", ctx))
    sizes2 = [4, 127, 128, 254, 258, 511, 512, 1024, 8192]
    tests = "\n".join(
        f"def test_private_{i}():\n    sample = ({seed!r} * {i//len(seed)+1})[:{i}]\n"
        + textwrap.indent(body, "    ")
        for i in sizes2
    )

    def repeat(task, patch, extra=None):
        a, b = [run(task, patch, extra_tests=extra) for _ in range(2)]
        check(a["tests"] == b["tests"] and a["failures"] == b["failures"], "unstable")
        return a["tests"]

    original = repeat(t, None)
    check(src(p) == src(t) and original[t["test"]] == "failed", "target drift")
    rows = []
    for arm, r in answers.items():
        code = patch(p, "edit", r)
        outcome = repeat(p, code, tests)
        score = repeat(t, code)
        rows.append(
            dict(
                arm=arm,
                receipt=digest(r),
                tokens=r["input"] + r["output"],
                model=r["model"],
                change=digest(code) if code else None,
                hidden=[
                    i
                    for i in sizes2
                    if outcome.get(suite + "::test_private_" + str(i)) == "passed"
                ],
                lost=sum(
                    outcome.get(k) != "passed"
                    for k, v in old["tests"].items()
                    if v == "passed"
                ),
                regressionTest=score.get(t["test"]) == "passed",
                regressions=sum(
                    score.get(k) != "passed"
                    for k, v in original.items()
                    if v == "passed"
                ),
            )
        )
    return dict(snapshot=p["base"], repo=p["repo"], sizes=sizes2, rows=rows)


if __name__ == "__main__":
    data = read(report / "composition.json")
    rows = [evaluate(t, r) for t, r in zip(tasks, data, strict=True) if r["checks"]]
    pin(report / "paired.json", rows, True)
    print(rows)
