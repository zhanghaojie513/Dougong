"""Use only the parent snapshot. Static calls propose files, runtime coverage decides."""

from harness import *


def calls(node):
    return {
        getattr(c.func, "id", getattr(c.func, "attr", None))
        for c in ast.walk(node)
        if isinstance(c, ast.Call)
    }


def rank(t):
    callers = {}
    tests = {}
    with tarfile.open(fileobj=io.BytesIO(git(t, "archive", t["base"]))) as tar:
        for f in tar:
            if not f.isfile() or not f.name.endswith(".py") or f.size > 1000000:
                continue
            try:
                tree = ast.parse(tar.extractfile(f).read())
            except (SyntaxError, ValueError):
                continue
            if "test" in Path(f.name).name:
                tests[f.name] = calls(tree)
            elif f.name == t["path"]:
                for node in ast.walk(tree):
                    if isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef)):
                        for name in calls(node):
                            callers.setdefault(name, set()).add(node.name)
    seen = set()
    layer = {t["name"]}
    while layer:
        for f in sorted(tests, key=lambda p: (-len(layer & tests[p]), p)):
            if layer & tests[f]:
                yield f
                del tests[f]
        seen.update(layer)
        layer = set().union(*(callers.get(n, set()) for n in layer)) - seen
    yield from sorted(tests)


def discover(t, limit=5):
    for i, path in enumerate(rank(t)):
        if i >= limit:
            break
        try:
            trial = dict(t, suite=[path])
            a = run(trial)
            if not any(a["tests"].get(n) == "passed" for n in a["calls"]):
                continue
            b = run(trial)
            if a["tests"] == b["tests"] and a["calls"] == b["calls"]:
                return dict(
                    path=path,
                    attempts=i + 1,
                    covered=len(a["calls"]),
                    tests=len(a["tests"]),
                )
        except (ValueError, subprocess.SubprocessError):
            continue


if __name__ == "__main__":
    out = {}
    for task in read(home / "tasks.json"):
        t = {k: task[k] for k in ["repo", "base", "name", "path"]}
        out[t["repo"]] = discover(t)
        print(t["repo"], out[t["repo"]], flush=True)
    (root / "discovery.json").write_bytes(encode(out))
