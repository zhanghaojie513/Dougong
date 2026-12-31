"""Intervene on parent target only. Detection is not semantic correctness."""

from experiment import *


def audit(t):
    original = src(t)
    node = ast.parse(original).body[0]
    node.body = [ast.Return(value=ast.Constant(None))]
    mutant = ast.unparse(ast.fix_missing_locations(node))
    parent = base(t)
    covered = {k for k in parent["calls"] if parent["tests"].get(k) == "passed"}
    record = dict(
        repo=t["repo"],
        covered=len(covered),
        paths=len(set(loc for k in covered for loc in parent["calls"][k])),
        mutant=digest(mutant),
    )
    try:
        result = observe(t, mutant)
        check(parent["tests"].keys() == result["tests"].keys(), "collection")
        detected = sorted(
            k
            for k in covered
            if result["tests"][k] == "failed" and k in result["calls"]
        )
        record.update(detected=detected)
    except (ValueError, subprocess.SubprocessError):
        record["detected"] = None
    print(
        t["repo"],
        len(covered),
        len(record["detected"]) if record["detected"] != None else None,
        flush=True,
    )
    return record


if __name__ == "__main__":
    with cf.ThreadPoolExecutor(3) as pool:
        pin(root / "sensitivity15", list(pool.map(audit, tasks)), True)
