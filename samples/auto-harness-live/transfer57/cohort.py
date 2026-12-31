from probe import *


def collect(final=False):
    frame = read(root / "names.json") + read(root / "second.json")
    ledger = []
    jobs = []
    private = []
    seen = set()
    for n in frame:
        f = root / (n.replace("/", "--") + ".screen")
        if not f.exists():
            break
        g = read(f)
        entry = {k: v for k, v in g.items() if k != "pair"}
        ledger.append(entry)
        if not g["pair"]:
            continue
        t, b = g["pair"]
        p = job(t)
        if (p / "unavailable").exists():
            entry["reason"] = "unavailable probe"
            continue
        if not (p / "probes").exists():
            break
        surface = plan(t)
        if re.search(
            r"\b(merkle|sha[0-9]+|hashlib|cryptographic|ecdsa|bitcoin|blockchain)\b",
            str(surface["slots"]),
            re.I,
        ):
            entry["reason"] = "scope"
            continue
        keys = {
            n.split("/")[0].lower(),
            digest(t["title"]),
            digest([s["text"] for s in surface["slots"]]),
        }
        if keys & seen:
            entry["reason"] = "duplicate"
            continue
        seen.update(keys)
        if len(jobs) >= 12:
            entry["reason"] = "budget"
            continue
        pin(p / "surface", surface, True)
        jobs.append(t)
        private.append(b)
    if final:
        check(
            len(ledger) == len(frame)
            and len(jobs) + sum(e["reason"] != "eligible" for e in ledger)
            == len(frame),
            "incomplete",
        )
        pin(folder / "screen.json", ledger, True)
        pin(folder / "tasks.json", jobs, True)
        pin(root / "hidden", private, True)
    return jobs


if __name__ == "__main__":
    print(len(collect(True)))
