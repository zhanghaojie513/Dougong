"""Run independent fixed arms while the online cohort waits for earlier screen records."""

from run58 import *

if __name__ == "__main__":
    arm = sys.argv[1]
    check(arm in ["single", "graph", "joint"], "arm")
    first = read(root / "wave1")
    for n in read(root / "names.json") + read(root / "extra.json"):
        f = root / (n.replace("/", "--") + ".retry")
        if not f.exists():
            continue
        r = read(f)
        if not r["pair"]:
            continue
        t = r["pair"][0]
        if (
            t in first
            or not entry(t)
            or re.search(r"\blive tests?\b", t["title"], re.I)
        ):
            continue
        evaluate(t, arm, arm)
