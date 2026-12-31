"""Replay only fixed-arm receipts. Policy observes selected local outcomes, never scores."""

from trial import *
import functools, itertools


def replay(rows):
    def step(history, r):
        mode = choose(history)
        a = r["arms"][mode]
        return dict(mode=mode, size=a["size"], safe=a["safe"], tokens=a["tokens"])

    selected = []
    for r in rows:
        selected.append(step(selected, r))

    def metric(row, mode):
        v = row["arms"][mode]
        return int(v["passed"]), v["tokens"]

    def total(modes):
        return [
            sum(v)
            for v in zip(*(metric(r, m) for r, m in zip(rows, modes, strict=True)))
        ]

    baseline = total(["edit"] * len(rows))
    forward = total([s["mode"] for s in selected])
    # Keep order in the cache key: floating point totals and tie breaks must match dispatch.
    hist = []
    counts = collections.Counter()

    @functools.lru_cache(None)
    def totals(order):
        return total(order)

    def visit(rest, assigned):
        if not rest:
            counts[tuple(totals(tuple(assigned)))] += 1
            return
        mode = choose(hist)
        for i in rest:
            assigned[i] = mode
            a = rows[i]["arms"][mode]
            hist.append(
                dict(mode=mode, size=a["size"], safe=a["safe"], tokens=a["tokens"])
            )
            visit(rest - {i}, assigned)
            hist.pop()

    visit(set(range(len(rows))), [None] * len(rows))
    n = sum(counts.values())
    check(n == math.factorial(len(rows)), "missing order")
    return dict(
        baseline=baseline,
        forward=forward,
        orders=n,
        better=sum(c for (p, t), c in counts.items() if p > baseline[0]),
        cheaper=sum(c for (p, t), c in counts.items() if t < baseline[1]),
        both=sum(
            c for (p, t), c in counts.items() if p > baseline[0] and t < baseline[1]
        ),
        successes={
            str(k): sum(c for (p, t), c in counts.items() if p == k)
            for k in sorted({p for p, t in counts})
        },
    )


if __name__ == "__main__":
    result = replay(read(root / "corrected"))
    print(result)
    pin(root / "orders", result, True)
