from screen import *

if __name__ == "__main__":
    names = read(root / "names.json") + read(root / "extra.json")
    with cf.ThreadPoolExecutor(3) as pool:
        futures = []
        for n in names:
            f = root / (n.replace("/", "--") + ".screen")
            if not f.exists():
                continue
            r = read(f)
            if (
                any(reason in ["surface", "old failures"] for _, reason in r["log"])
                and not r["pair"]
            ):
                futures.append(pool.submit(screen, n, "early"))
        for q in futures:
            q.result()
