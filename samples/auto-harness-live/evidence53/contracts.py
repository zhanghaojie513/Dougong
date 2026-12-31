"""Extract versioned, unambiguous literal expectations independently of candidate patches."""

from mine import *
import functools, time


def assertions(raw):
    try:
        tree = ast.parse(raw)
    except (ValueError, SyntaxError):
        return {}
    rows = {}
    for owner in [tree] + [n for n in ast.walk(tree) if isinstance(n, ast.ClassDef)]:
        for method in owner.body:
            if not isinstance(method, ast.FunctionDef) or not method.name.startswith(
                "test"
            ):
                continue
            name = getattr(owner, "name", "") + "::" + method.name
            for node in ast.walk(method):
                if (
                    isinstance(node, ast.Assert)
                    and isinstance(node.test, ast.Compare)
                    and len(node.test.ops) == 1
                    and isinstance(node.test.ops[0], ast.Eq)
                ):
                    a, b = node.test.left, node.test.comparators[0]
                elif (
                    isinstance(node, ast.Call)
                    and isinstance(node.func, ast.Attribute)
                    and node.func.attr == "assertEqual"
                    and len(node.args) >= 2
                ):
                    a, b = node.args[:2]
                else:
                    continue
                if isinstance(b, ast.Call):
                    a, b = b, a
                if not isinstance(a, ast.Call) or not isinstance(b, ast.Constant):
                    continue
                try:
                    for v in a.args + [x.value for x in a.keywords]:
                        ast.literal_eval(v)
                except (TypeError, ValueError):
                    continue
                key = (name, ast.unparse(a))
                rows[key] = ast.unparse(b) if key not in rows else None
    return {k: v for k, v in rows.items() if v is not None}


def vector(title, rows):
    q = words(title)
    terms = {k: words(k[1] + " " + v) for k, v in rows.items()}
    cnt = collections.Counter(w for s in terms.values() for w in s)

    def features(k):
        n, c = k
        s = terms[k]
        return [
            len(q & words(n)),
            len(q & words(c)),
            len(q & words(rows[k])),
            len(q & s) / max(1, len(q | s)),
            sum(math.log((1 + len(rows)) / (1 + cnt[w])) for w in sorted(q & s)),
            len(s),
        ]

    return {k: features(k) for k in rows}


def history(item):
    p, t = item

    def g(*args):
        return subprocess.check_output(
            ["git", "-C", p, *args], stderr=subprocess.DEVNULL
        )

    @functools.lru_cache(64)
    def load(rev, path):
        return assertions(g("show", rev + ":" + path))

    records = []
    log = g(
        "log",
        "-120",
        "--no-merges",
        "--format=@@%H %P %s",
        "--name-only",
        "--diff-filter=M",
        t["base"],
        "--",
        "*test*.py",
    ).decode(errors="replace")
    for entry in log.split("@@")[1:]:
        header, *files = entry.splitlines()
        if not re.match(r"\w{40} \w{40} ", header):
            continue
        h, parent, title = header.split(" ", 2)
        for path in sorted(set(files) - {""})[:5]:
            if not re.fullmatch(r"[\w./-]+\.py", path):
                continue
            try:
                a, b = load(parent, path), load(h, path)
            except subprocess.CalledProcessError:
                continue
            keys = sorted(a.keys() & b.keys())
            if not keys:
                continue
            v = vector(title, a)
            records.append([h, path, [[v[k], a[k] != b[k]] for k in keys]])
    pin(root / (p.name + ".labels"), records, True)
    print(
        p.name,
        len(records),
        sum(len(x) for _, _, x in records),
        sum(y for _, _, x in records for _, y in x),
        flush=True,
    )


def corpus():
    for batch in (52, 53):
        folder = here.parent / "contract52" if batch == 52 else here
        for t in read(folder / "tasks.json") + (
            read(folder / "holdout.json") if batch == 52 else []
        ):
            yield root.parent / ("transfer" + str(batch)) / "repos" / t["repo"].replace(
                "/", "--"
            ), dict(repo=t["repo"], base=t["base"])


if __name__ == "__main__":
    with cf.ThreadPoolExecutor(4) as pool:
        list(pool.map(history, corpus()))
