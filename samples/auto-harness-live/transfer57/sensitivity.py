"""Enumerate every replacement of a fixed receipt by its identically prompted online duplicate.
This is a sensitivity analysis, not independent draws or additional experiments."""

from itertools import product
from verify57 import *


def compare(tasks, swap):
    history = []
    gain = cost = 0
    for task, use in zip(tasks, swap, strict=True):
        rows = task["rows"]
        duplicate = rows["online"]
        check(rows[duplicate["mode"]]["request"] == duplicate["request"])
        table = {k: rows[k] for k in ["single", "graph"]}
        if use:
            table[duplicate["mode"]] = duplicate
        choice = choose(history)
        selected = table[choice]
        history.append(
            dict(Solver=choice, Tokens=tokens(selected), Retained=selected["retained"])
        )
        gain += int(selected["success"]) - int(table["single"]["success"])
        cost += tokens(selected) - tokens(table["single"])
    return gain, cost


if __name__ == "__main__":
    verify()
    tasks = read(report / "results.json")["tasks"]
    variants = [
        compare(tasks, swap) for swap in product([False, True], repeat=len(tasks))
    ]
    print(
        "success delta",
        Counter(x for x, y in variants),
        "token delta",
        min(y for x, y in variants),
        max(y for x, y in variants),
        "both better",
        sum(x > 0 and y < 0 for x, y in variants),
    )
