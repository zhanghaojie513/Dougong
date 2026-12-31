from exact import *


def qualify(n):
    key = n.replace("/", "--")
    f = root / (key + ".checked")
    q = root / (key + ".exact")
    if q.exists():
        return
    row = read(f)
    if not row["pair"]:
        return
    if excluded.search(str(row["pair"])):
        return
    t, b = row["pair"]
    try:
        public = exact(t)
        check(
            any(public["tests"].get(k) == "passed" for k in public["calls"]),
            "old target",
        )
        hidden = exact(dict(t, **b), blind=True)
        check(
            any(
                k in hidden["calls"] and hidden["tests"].get(k) == "failed"
                for k in b["targets"]
            ),
            "new target",
        )
        pin(run_dir(t) / "old", simplify(public), True)
        pin(q, dict(status="qualified", pair=row["pair"]), True)
        print("qualified", n, flush=True)
    except (ValueError, subprocess.SubprocessError, KeyError) as e:
        pin(q, dict(status=type(e).__name__), True)


if __name__ == "__main__":
    names = read(root / "origins.json") + read(root / "block.json")
    with cf.ThreadPoolExecutor(3) as pool:
        list(pool.map(qualify, names))
