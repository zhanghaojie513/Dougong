from exact import *


def collect(final=False):
    names = read(root / "origins.json") + read(root / "block.json")
    ledger = []
    public = []
    private = []
    seen = set()
    for n in names:
        key = n.replace("/", "--")
        status = root / (key + ".checked")
        if not status.exists():
            break
        s = read(status)
        entry = {k: v for k, v in s.items() if k != "pair"}
        ledger.append(entry)
        if not s["pair"]:
            continue
        if excluded.search(str(s["pair"])):
            entry["reason"] = "out of scope"
            continue
        q = root / (key + ".exact")
        if not q.exists():
            break
        result = read(q)
        if "pair" not in result:
            entry["reason"] = "exact coverage unavailable"
            continue
        t, b = result["pair"]
        keys = {
            digest(t["title"].lower()),
            digest(ast.dump(ast.parse(src(t)))),
            digest(t["repo"].split("/")[0].lower()),
        }
        if keys & seen:
            entry["reason"] = "duplicate"
            continue
        seen.update(keys)
        if len(public) >= 18:
            entry["reason"] = "budget"
            continue
        public.append(t)
        private.append(b)
    if len(public) == 18 or final:
        check(len(public) == 18 or len(ledger) == len(names), "missing screens")
        pin(folder / "tasks.json", public, True)
        pin(root / "blind", private, True)
    if final:
        check(len(ledger) == len(names), "screen incomplete")
        pin(folder / "screen.json", ledger, True)
    return public


if __name__ == "__main__":
    collect(True)
