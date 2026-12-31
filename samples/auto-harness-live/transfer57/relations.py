"""Diagnostic only. Compare stable scalar calls without assuming shared business semantics."""

from itertools import combinations
from study import *


def inspect_calls(t):
    d = job(t)
    old, repeat = [read(d / p) for p in ("before", "repeat")]
    values = collections.defaultdict(lambda: collections.defaultdict(set))
    for k, v in old["trace"].items():
        if old["tests"].get(k) != "passed" or repeat["trace"].get(k) != v:
            continue
        for method, x, y in v[2]:
            if production(method.split(":")[0]):
                values[method][x].add(y)
    edges = graph(old)[1]
    stats = collections.Counter()
    for a, b in combinations(values, 2):
        if not cross((a, b)):
            continue
        common = values[a].keys() & values[b].keys()
        matching = {x for x in common if len(values[a][x] | values[b][x]) == 1}
        if len(matching) < 3:
            continue
        if matching != common:
            kind = "conflict"
        elif (a, b) in edges or (b, a) in edges:
            kind = "directDependency"
        elif all(values[a][x] == {x} for x in matching):
            kind = "identity"
        elif len({next(iter(values[a][x])) for x in matching}) == 1:
            kind = "constant"
        else:
            kind = "unverified"
        stats[kind] += 1
    return dict(base=t["base"], methods=len(values), pairs=stats)


if __name__ == "__main__":
    records = [inspect_calls(t) for t in read(folder / "tasks.json")]
    pin(
        folder.parents[2] / "docs/auto-harness-history/study-57/relations.json",
        records,
        True,
    )
    print(sum((r["pairs"] for r in records), collections.Counter()))
