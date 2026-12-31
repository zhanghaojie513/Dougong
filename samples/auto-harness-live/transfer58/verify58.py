"""Pure stdlib reconstruction of the published dispatch and paired sensitivity."""

from pathlib import Path
from collections import Counter
from itertools import product
import json, hashlib, math

folder = Path(__file__).resolve().parent
report = folder.parents[2] / "docs/auto-harness-history/study-58"


def read(p):
    return json.loads(p.read_bytes())


def check(ok):
    if not ok:
        raise ValueError("inconsistent records")


def digest(x):
    return hashlib.sha256(
        json.dumps(x, sort_keys=True, separators=(",", ":")).encode()
    ).hexdigest()


def tokens(r):
    return r["input"] + r["output"]


def choose(h):
    def value(k):
        data = [r for r in h if r["Solver"] == k]
        if not data:
            return math.inf
        return (
            sum(r["Retained"] for r in data)
            + math.sqrt(2 * math.log(len(h) + 1) * len(data))
        ) / sum(r["Tokens"] for r in data)

    return max(["single", "graph"], key=value)


def run(data, arm, swap=None):
    h = []
    batch = []
    base = []
    for i, t in enumerate(data["tasks"]):
        rows = t["rows"].copy()
        o = rows["online"]
        check(o["request"] == rows[o["mode"]]["request"])
        if swap and swap[i]:
            rows[o["mode"]] = o
        if arm in ("online", "paired"):
            mode = choose(h)
            r = o if arm == "online" else rows[mode]
            if swap is None:
                check(
                    data["choices"][arm][i]
                    == dict(mode=mode, response=r["response"], history=digest(h))
                )
        else:
            r = rows[arm]
            mode = arm
        check(r["mode"] == mode)
        h.append(
            dict(
                Family=t["repo"].split("/")[0].lower(),
                Solver=mode,
                Tokens=tokens(r),
                Retained=r["state"] == "preserved",
            )
        )
        batch.append(r)
        base.append(rows["single"])
    return batch, base


def total(rows):
    return sum(r["success"] for r in rows), sum(tokens(r) for r in rows)


def verify():
    data = read(report / "results.json")
    tasks = data["tasks"]
    n = len(tasks)
    ids = [t["base"] for t in tasks]
    check(0 < n <= 12 and len(set(ids)) == n)
    check(
        ids
        == [t["base"] for t in read(folder / "cohort.json")]
        == [b["base"] for b in read(report / "blind.json")]
        == [x["id"] for x in data["sdk"]]
    )
    check(
        [t["repo"] for t in tasks]
        == [
            r["repo"] for r in read(folder / "screen.json") if r["reason"] == "eligible"
        ]
    )
    rows = [r for t in tasks for r in t["rows"].values()]
    check(len(rows) == len(set(x["response"] for x in rows)) == 4 * n)
    for t in tasks:
        for k, r in t["rows"].items():
            check(r["arm"] == k and r["input"] > 0 and r["output"] > 0)
            check(r["success"] == (r["blind"] and r["state"] == "preserved"))
            check(
                not r["blind"]
                or t["stable"]
                and r["solved"] == t["targets"]
                and r["files"] > 0
            )
            check(not r["omissions"] or len(r["omissions"]) == r["files"] > 1)
    print("screen", Counter(r["reason"] for r in read(folder / "screen.json")))
    print(
        "tasks",
        n,
        "requests",
        len(rows),
        "tokens",
        sum(tokens(r) for r in rows),
        "tests",
        sum(t["tests"] for t in tasks),
        "old failures",
        sum(t["failures"] for t in tasks),
        "clean",
        sum(not t["failures"] for t in tasks),
        "targets",
        sum(t["targets"] for t in tasks),
    )
    print(
        "literal claims",
        sum(t["coverage"]["literal"] for t in tasks if t["coverage"]),
        "localized",
        sum(t["coverage"]["local"] for t in tasks if t["coverage"]),
    )
    print(
        "sensitive",
        sum(x["ExecutionEvidence"]["sensitive"] for x in data["sdk"]),
        "repositories",
        sum(x["ExecutionEvidence"]["sensitive"] > 0 for x in data["sdk"]),
        "cross-file",
        sum(x["ExecutionEvidence"]["crossFile"] > 0 for x in data["sdk"]),
    )
    print(
        "sdk",
        Counter(x["Feedback"] for x in data["sdk"]),
        "prior",
        Counter(x["Feedback"] for x in data["prior"]),
    )
    for arm in ("single", "graph", "joint", "online", "paired"):
        batch, _ = run(data, arm)
        print(
            arm,
            total(batch),
            "clean subset",
            total([r for t, r in zip(tasks, batch) if not t["failures"]]),
            [total(batch[i : i + 3]) for i in range(0, n, 3)],
            Counter(r["state"] for r in batch),
            Counter(r["mode"] for r in batch),
        )
    print(
        "multi",
        [
            (t["repo"], k, r["success"], r["omissions"])
            for t in tasks
            for k, r in t["rows"].items()
            if r["files"] > 1
        ],
    )
    variants = []
    for swap in product([False, True], repeat=n):
        a, b = run(data, "paired", swap)
        variants.append(tuple(i - j for i, j in zip(total(a), total(b))))
    print(
        "sensitivity",
        Counter(i for i, j in variants),
        min(j for i, j in variants),
        max(j for i, j in variants),
        "both better",
        sum(i > 0 and j < 0 for i, j in variants),
    )


if __name__ == "__main__":
    verify()
