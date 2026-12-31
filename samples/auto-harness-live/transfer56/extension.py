"""Use all remaining qualified families, independent of first block scores."""

from measure import *

if __name__ == "__main__":
    pairs = [
        read(root / (s["repo"].replace("/", "--") + ".exact"))["pair"]
        for s in read(folder / "screen.json")
        if s["reason"] == "budget"
    ]
    check(len(pairs) == 11, "frame")
    jobs, labels = map(list, zip(*pairs))
    pin(folder / "additional.json", jobs, True)
    pin(root / "additional.blind", labels, True)
    with cf.ThreadPoolExecutor(3) as pool:
        list(pool.map(measure, jobs))
