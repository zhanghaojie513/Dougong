"""Recompute the public statistics without network, model access or target repositories."""

from pathlib import Path

(Path(__file__).resolve().parents[3] / "artifacts/transfer53").mkdir(
    parents=True, exist_ok=True
)
from order import replay
from trial import choose, read, here, check, root, encode, digest
from contracts import corpus
from forecast import fit, evaluate
import sys, collections, json

folder = here.parents[2] / "docs/auto-harness-history/study-53"


def export():
    folder.mkdir(exist_ok=True)
    samples = []
    for p, t in corpus():
        rows = read(root / (p.name + ".labels"))
        freq = collections.Counter(
            (tuple(x), y) for _, _, items in rows for x, y in items
        )
        samples.append(
            dict(
                repo=t["repo"],
                history=digest(rows),
                counts=[[list(x), y, n] for (x, y), n in sorted(freq.items())],
            )
        )
    (folder / "features.json").write_bytes(encode(samples) + b"\n")
    data = {
        name: read(root / name)
        for name in ["corrected", "forecast", "orders", "audit", "expanded"]
    }
    data["extra"] = read(root / "extra/scores")
    data["seals"] = {
        name: digest(read(root / name))
        for name in ["seal", "verified.seal", "extra/seal", "reviews"]
    }
    (folder / "results.json").write_text(
        json.dumps(data, ensure_ascii=False, indent=2) + "\n"
    )


def verify():
    data = read(folder / "results.json")
    groups = []
    for i, section in enumerate(read(folder / "features.json")):
        rows = [(x, y) for x, y, n in section["counts"] for _ in range(n)]
        if i >= 12:
            observed = data["forecast"][i - 12]
            check(
                observed["history"] == section["history"]
                and observed["repo"] == section["repo"],
                "history",
            )
            for key, model in [
                ("frozen", fit(groups[:12], False)),
                ("pooled", fit(groups, False)),
                ("balanced", fit(groups, True)),
            ]:
                check(evaluate(model, rows) == observed[key], key)
        groups.append(rows)
    check(len(groups) == 21, "corpus")
    tasks = data["corrected"] + data["extra"]
    history = []
    for row in tasks:
        obs = row["arms"]["online"]
        check(choose(history) == obs["mode"], "online choice")
        history.append({k: obs[k] for k in ("mode", "tokens", "size", "safe")})
        for a in row["arms"].values():
            check(
                a["tokens"] > 0 and a["passed"] == (a["blind"] and a["safe"]), "outcome"
            )
    for arm in ("edit", "compact", "online"):
        print(
            arm,
            sum(r["arms"][arm]["passed"] for r in tasks),
            sum(r["arms"][arm]["tokens"] for r in tasks),
        )
    for key in ("frozen", "pooled", "balanced"):
        print(
            key,
            {
                k: sum(r[key][k] for r in data["forecast"])
                for k in ("tp", "fp", "fn", "tn")
            },
        )
    print(
        "review",
        {
            k: sum(r[k] for r in data["audit"]["review"])
            for k in ("tokens", "positive", "tp", "fp", "unresolved", "abstained")
        },
    )
    check(replay(data["corrected"]) == data["orders"], "order")
    print(data["orders"])


if __name__ == "__main__":
    if "--export" in sys.argv:
        export()
    verify()
