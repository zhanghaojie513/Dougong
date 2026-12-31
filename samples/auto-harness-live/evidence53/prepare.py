from mine import *


def select(p):
    log = []
    for row in read(p):
        t = {k: v for k, v in row.items() if k not in ("fix", "tests")}
        if re.search(
            r"backtrack|denial|overflow|malicious|redos|hang|crash|dos attack",
            t["title"],
            re.I,
        ):
            continue
        match = discover(t, limit=3)
        log.append([t["base"], match])
        if match:
            print(t["repo"], t["name"], match, t["title"], flush=True)
            pin(
                root / (p.stem + ".ready"),
                dict(row, suite=[match["path"]], attempts=log),
                True,
            )
            return
    print("miss", p.stem, flush=True)


if __name__ == "__main__":
    with cf.ThreadPoolExecutor(4) as pool:
        list(
            pool.map(
                select,
                [
                    p
                    for p in sorted(root.glob("*.pool"))
                    if p.stem not in ("sloria--marshmallow", "kvesteri--validators")
                    and not p.with_suffix(".ready").exists()
                ],
            )
        )
