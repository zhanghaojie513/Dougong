from mine import *
from babel.messages.catalog import PYTHON_FORMAT
from functools import lru_cache
import copy


def parse(x, kind):
    if kind == "percent":
        return [
            k for k, fmt, t in PYTHON_FORMAT.findall(x) if k and not fmt and t == "s"
        ]
    return [
        k
        for _, k, fmt, conv in string.Formatter().parse(x)
        if k is not None and not fmt and not conv
    ]


def contract(r):
    x, y = r["source"], r["before"]
    a, b = tokens(x), tokens(y)
    missing = set(a) - set(b)
    if len(a) != len(b) or len(set(b)) != len(b) or len(missing) != 1:
        return None
    return field.sub(lambda m: m.group() if m.group() in a else next(iter(missing)), y)


def accepts(r, z):
    x, y = r["source"], r["before"]
    if (
        not isinstance(z, str)
        or len(z) > 600
        or literal(y) != literal(z)
        or not fault(x, y)
    ):
        return False
    if style(x) != style(z) or fault(x, z):
        return False
    a, b, c = [parse(t, style(x)) for t in (x, y, z)]
    if (
        len(b) != len(a)
        or len(b) != len(set(b))
        or len(set(a) - set(b)) != 1
        or sorted(a) != sorted(c)
    ):
        return False
    if any(i in a and i != j for i, j in zip(b, c)):
        return False
    for seed in (19, 71):
        observed = render(x, z, seed)
        for i in range(len(a)):
            if observed.count("⟦" + sha(enc([seed, i]))[:20] + "⟧") != 1:
                return False
    return True


@lru_cache(None)
def load(repo, rev, path):
    check(
        git(repo, "remote", "get-url", "origin").decode().strip().lower()
        == ("https://github.com/" + repo + ".git").lower(),
        "origin",
    )
    raw = git(repo, "show", rev + ":" + path)
    return sha(raw), entries(raw) if path.endswith(".po") else json.loads(raw)


def item(obj, r):
    if "key" in r:
        for key in r["key"]:
            obj = obj[key]
        return obj
    (e,) = [
        e
        for e in obj
        if e.msgid == r["source"]
        and e.msgctxt == r["context"]
        and not e.obsolete
        and not e.fuzzy
        and not e.msgid_plural
    ]
    return e


def get(obj, r):
    v = item(obj, r)
    return v if isinstance(v, str) else v.msgstr


def put(obj, r, value):
    if "key" in r:
        for k in r["key"][:-1]:
            obj = obj[k]
        obj[r["key"][-1]] = value
    else:
        item(obj, r).msgstr = value


def inspect(r):
    repo, rev = r["repo"], r["commit"]
    h, obj = load(repo, rev, r["path"])
    check(
        h == r["blob"] and get(obj, r) == expand(r["before"], r.get("double")), "target"
    )
    if "key" in r:
        x = get(load(repo, rev, r["base"])[1], r) if "base" in r else r["key"][-1]
        check(x == expand(r["source"], r.get("double")), "source")
    check(style(r["source"]) and fault(r["source"], r["before"]), "no fault")
    return obj


def materialize(r, z):
    if not accepts(r, z):
        return False
    obj = copy.deepcopy(inspect(r))
    before = get(obj, r)
    put(obj, r, expand(z, r.get("double")))
    ispo = "key" not in r
    raw = str(obj).encode() if ispo else enc(obj)
    after = entries(raw) if ispo else json.loads(raw)
    check(get(after, r) == expand(z, r.get("double")), "roundtrip")
    put(after, r, before)
    original = inspect(r)
    check(str(after) == str(original) if ispo else after == original, "collateral")
    return True


def select():
    rows = []
    for p in sorted((root / "candidates").iterdir()):
        seen = set()
        for r in read(p):
            a, b = tokens(r["source"]), tokens(r["before"])
            if any(t.startswith("{") and t[1:-1].strip() != t[1:-1] for t in b):
                continue
            if len(a) != len(b) or r["source"] in seen or len(seen) >= 5:
                continue
            seen.add(r["source"])
            owner = r["repo"].split("/")[0]
            r["wave"] = {"readthedocs": 1, "pretix": 2, "frappe": 3}.get(
                owner, 4 if owner != "nextcloud" else 5
            )
            inspect(r)
            rows.append(r)
    return sorted(rows, key=lambda r: r["wave"])


if __name__ == "__main__":
    rows = select()
    for r in rows:
        print(r["wave"], r["repo"], materialize(r, contract(r)), flush=True)
    pin(root / "tasks.json", rows, True)
