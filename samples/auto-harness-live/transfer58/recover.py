from screen import *

if __name__ == "__main__":
    done = set()
    with cf.ThreadPoolExecutor(3) as pool:
        futures = []
        while True:
            files = sorted(root.glob("*.screen"))
            for f in files:
                if f in done:
                    continue
                done.add(f)
                x = read(f)
                if x["reason"] == "no match" and x["log"]:
                    first = f.with_suffix(".early")
                    if not first.exists() or not read(first)["pair"]:
                        futures.append(pool.submit(screen, x["repo"], True))
            if (root / "extra.json").exists() and len(done) >= sum(
                len(read(root / (n + ".json"))) for n in ("names", "extra")
            ):
                break
            time.sleep(3)
        for f in futures:
            f.result()
