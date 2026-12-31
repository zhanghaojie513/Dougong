"""Diagnostic only. Separate an added check from replacement of an existing expected value."""

from history import *


def checks(body):
    result = collections.defaultdict(set)
    for node in ast.walk(ast.parse(body)):
        if (
            isinstance(node, ast.Assert)
            and isinstance(node.test, ast.Compare)
            and len(node.test.ops) == 1
            and isinstance(node.test.ops[0], ast.Eq)
        ):
            left, right = node.test.left, node.test.comparators[0]
        elif (
            isinstance(node, ast.Call)
            and isinstance(node.func, ast.Attribute)
            and node.func.attr == "assertEqual"
            and len(node.args) >= 2
        ):
            left, right = node.args[:2]
        else:
            continue
        if isinstance(left, ast.Constant):
            left, right = right, left
        if isinstance(right, ast.Constant) and isinstance(left, ast.Call):
            result[ast.dump(left)].add(ast.dump(right))
    return result


def transition(old, new):
    if not old or not new:
        return "unresolved"
    if old == new:
        return "unchanged"
    a, b = checks(old), checks(new)
    if any(len(a[k]) == len(b[k]) == 1 and a[k] != b[k] for k in a.keys() & b.keys()):
        return "replaced"
    if collections.Counter(old.splitlines()) <= collections.Counter(new.splitlines()):
        return "extended"
    return "other"


def audit(tasks, results):
    output = []
    for t, score in zip(tasks, results, strict=True):
        files = {}
        for k, is_new_failure in score["labels"].items():
            if not is_new_failure:
                continue
            path, name = k.split("::", 1)
            if path not in files:
                files[path] = [
                    methods(git(t, "show", rev + ":" + path))
                    for rev in (t["base"], t["fix"])
                ]
            kind = transition(*(table.get(name.split("[")[0]) for table in files[path]))
            output.append(dict(repo=t["repo"], test=k, transition=kind))
    return output


if __name__ == "__main__":
    from seal import verify, tasks, holdout

    verify()
    data = audit(
        tasks, read(root / ("holdout-blind.json" if holdout else "blind.json"))
    )
    print(collections.Counter(x["transition"] for x in data))
    if not holdout:
        (
            here.parents[2] / "docs/auto-harness-history/study-52/transitions.json"
        ).write_text(json.dumps(data, indent=2) + "\n")
