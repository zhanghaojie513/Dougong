from catalog import *


def flatten(o, k=()):
    if isinstance(o, str):
        yield k, o
    if isinstance(o, dict):
        for a, b in o.items():
            yield from flatten(b, k + (a,))


def norm(t, double):
    return t.replace("{{", "{").replace("}}", "}") if double else t


def expand(t, double):
    return t.replace("{", "{{").replace("}", "}}") if double else t


def mine(repo, prefix):
    d = local(repo)
    paths = sorted((d / prefix).rglob("*.json"))
    base = next(
        (p for p in paths if re.search("/en(-[Uu][Ss]|_US)?[./]", str(p))), None
    )
    if not base:
        return []
    rev = git(repo, "rev-parse", "HEAD").decode().strip()
    src = dict(flatten(read(base)))
    rows = []
    for p in paths:
        if base == p or (base.parent != p.parent and base.name != p.name):
            continue
        try:
            values = dict(flatten(read(p)))
        except ValueError:
            continue
        digest = sha(p.read_bytes())
        for k, y in values.items():
            x = src.get(k)
            if not x or not y or max(len(x), len(y)) > 300 or "{" not in x or x == y:
                continue
            double = "{{" in x
            a, b = [norm(t, double) for t in [x, y]]
            if expand(a, double) != x or expand(b, double) != y or not style(a):
                continue
            if any(c in literal(b) for c in "{}%") or any(c in x + y for c in "\0⟦⟧"):
                continue
            if not all(re.fullmatch(r"\{[\w -]{1,60}\}", v) for v in tokens(b)):
                continue
            if not tokens(b) or tokens(a) == tokens(b):
                continue
            err = fault(a, b)
            if err:
                rows.append(
                    dict(
                        repo=repo,
                        commit=rev,
                        path=str(p.relative_to(d)),
                        base=str(base.relative_to(d)),
                        blob=digest,
                        key=k,
                        double=double,
                        source=a,
                        before=b,
                        error=err,
                    )
                )
    return rows


if __name__ == "__main__":
    for line in (home / "sources.txt").read_text().splitlines():
        repo, p = line.split()
        try:
            rows = mine(repo, p)
        except StopIteration:
            continue
        print(repo, len(rows), len(set(r["source"] for r in rows)), flush=True)
        (root / "candidates" / (repo.replace("/", "--") + ".json")).write_bytes(
            enc(rows)
        )
