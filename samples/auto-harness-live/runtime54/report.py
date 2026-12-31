"""Export public aggregates and reproduce SDK choices without access to upstream repositories."""

from pathlib import Path
import sys, json, subprocess, tempfile, collections

folder = Path(__file__).resolve().parent
repo = folder.parents[2]
dest = repo / "docs/auto-harness-history/study-54/results.json"


def read_json(p):
    return json.loads(p.read_bytes())


def export():
    from score54 import root, files, pin, digest, tasks

    pin(root / "seal", files(), False)
    rows = read_json(root / "scores")
    for t, row in zip(tasks, rows, strict=True):
        key = t["base"]
        row["decision"] = read_json(root / (key + ".decision"))
        row["observation"] = read_json(root / (key + ".verdict"))
        for arm, a in row["arms"].items():
            stem = root / arm / key
            response = read_json(stem.with_suffix(".response"))
            assert (
                response["model"] == "glm-5.3-flash"
                and digest(response) == a["response"]
            )
            assert a["input"] == response["input"] and a["output"] == response["output"]
    data = dict(
        model="glm-5.3-flash",
        seal=digest(files()),
        scores=rows,
        additionalCallers=read_json(root / "callers"),
        history=read_json(root / "receipts15"),
        sensitivity=read_json(root / "sensitivity15"),
    )
    dest.parent.mkdir(exist_ok=True)
    dest.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n")


def verify():
    data = read_json(dest)
    rows = data["scores"]
    exe = folder.parent / "bin/Release/net11.0/auto-harness-live"
    assert len(rows) == 15 and len({r["base"] for r in rows}) == 15
    with tempfile.TemporaryDirectory() as tmp:
        for i, (t, r, h) in enumerate(
            zip(read_json(folder / "tasks.json"), rows, data["history"], strict=True)
        ):
            assert (
                r["base"] == t["base"] == h["id"]
                and r["repo"] == t["repo"]
                and h["family"] == t["repo"].split("/")[0].lower()
            )
            (Path(tmp) / "experience.json").write_text(json.dumps(data["history"][:i]))
            actual = json.loads(
                subprocess.check_output(
                    [exe, "runtime54", tmp],
                    input=json.dumps(dict(family=h["family"])).encode(),
                )
            )
            assert (
                actual == r["decision"]
                and actual["mode"] == r["arms"]["online"]["mode"] == h["strategy"]
            )
            assert h["candidateTokens"] == r["arms"]["online"]["tokens"]
            for v in r["arms"].values():
                assert (
                    v["passed"] == (v["preserved"] and v["blind"])
                    and v["input"] + v["output"] == v["tokens"] > 0
                )

    def summary(batch):
        return {
            arm: (
                sum(x["arms"][arm]["passed"] for x in batch),
                sum(x["arms"][arm]["tokens"] for x in batch),
            )
            for arm in ["edit", "context", "online"]
        }

    for i in range(0, len(rows), 3):
        print(i // 3 + 1, summary(rows[i : i + 3]))
    print("all", summary(rows))
    print("covered", summary([r for r in rows if r.get("reached")]))
    print("errors", [(r["repo"], r["error"]) for r in rows if "error" in r])
    print(
        "test counts",
        sum(r["tests"] for r in rows),
        sum(r["covered"] for r in data["sensitivity"]),
        sum(r["covered"] for r in data["sensitivity"] if r["detected"] is not None),
        sum(len(r["detected"] or []) for r in data["sensitivity"]),
    )
    for arm in ["edit", "context", "online"]:
        print(
            arm,
            collections.Counter(v["arms"][arm]["stop"] for v in rows),
            {
                k: sum(r["arms"][arm][k] for r in rows)
                for k in ["valid", "preserved", "blind", "passed"]
            },
        )
    print("states", collections.Counter(r["observation"]["state"] for r in rows))


if __name__ == "__main__":
    if not __debug__:
        raise RuntimeError("Verification requires Python assertions.")
    if "--export" in sys.argv:
        export()
    verify()
