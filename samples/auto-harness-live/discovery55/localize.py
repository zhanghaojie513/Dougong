from find55 import *


def locations(t, r):
    path = t["suite"][0]
    table = ast.parse(git(t, "show", t["base"] + ":" + path))
    changes = git(t, "diff", "-U0", t["base"] + "^", t["base"], "--", path).decode(
        errors="replace"
    )
    changed = {
        n
        for i, j in re.findall(r"^@@ .*?\+(\d+)(?:,(\d+))? @@", changes, re.M)
        for n in range(int(i), int(i) + int(j or 1))
    }
    for k, v in r["failures"].items():
        if v["error"] not in (
            "AssertionError",
            "Failed",
            "ValueError",
            "TypeError",
            "KeyError",
            "IndexError",
            "NotImplementedError",
            "AttributeError",
        ):
            continue
        lines = [i for p, i in v["lines"] if p == path]
        for f in ast.walk(table):
            if (
                not isinstance(f, ast.FunctionDef)
                or not f.name.startswith("test")
                or not any(f.lineno <= i <= f.end_lineno for i in lines)
            ):
                continue
            if not any(f.lineno <= i <= f.end_lineno for i in changed):
                continue
            trace = r["trace"][k]
            locs = []
            for p, name, i, direct in trace:
                if (
                    not re.fullmatch(r"[\w./-]+\.py", p)
                    or p.startswith("/")
                    or ".." in p
                    or name.startswith("__")
                    and name not in ("__init__", "__exit__")
                ):
                    continue
                try:
                    tree = ast.parse(git(t, "show", t["base"] + ":" + p))
                except Exception:
                    continue
                for node in ast.walk(tree):
                    if (
                        not isinstance(node, ast.FunctionDef)
                        or node.name != name
                        or i
                        not in [node.lineno, *[d.lineno for d in node.decorator_list]]
                        or node.end_lineno - node.lineno > 110
                    ):
                        continue
                    score = (
                        max(
                            [
                                j + 1
                                for j, (pp, ii) in enumerate(v["lines"])
                                if pp == p and node.lineno <= ii <= node.end_lineno
                            ]
                            or [0]
                        ),
                        name == "__exit__"
                        and any(isinstance(n, ast.With) for n in ast.walk(f)),
                        name in ast.unparse(f),
                        direct,
                        name not in ("__init__", "__exit__"),
                        node.end_lineno - node.lineno,
                    )
                    locs.append((score, p, name, node.lineno))
            if locs:
                _, p, name, line = max(locs)
                yield dict(t, path=p, name=name, line=line, test=k)


if __name__ == "__main__":
    for p in sorted(root.glob("*.scan")):
        t, r = read(p)
        if not r:
            continue
        try:
            x = next(locations(t, r), None)
            if x:
                print(
                    x["repo"],
                    x["base"][:7],
                    x["name"],
                    x["test"][:74],
                    t["title"][:65],
                    flush=True,
                )
                pin(p.with_suffix(".localized"), x, True)
        except (SyntaxError, ValueError, subprocess.SubprocessError):
            pass
