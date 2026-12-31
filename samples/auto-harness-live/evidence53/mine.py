"""Benchmark curator. Only title and parent cross into localization."""

from pathlib import Path
import sys, re, math, collections, concurrent.futures as cf

here = Path(__file__).resolve().parent
sys.path.insert(0, str(here.parent / "trace51"))
import harness

harness.root = here.parents[2] / "artifacts/transfer53"
from harness import *
from discover import discover


def words(s):
    return set(
        re.findall("[a-z0-9]{3,}", re.sub("([a-z])([A-Z])", r"\1 \2", s).lower())
    ) - set(
        "the and for with from when use not fix fixes fixed error bug incorrect this that should".split()
    )


def localize(t):
    docs = []
    with tarfile.open(fileobj=io.BytesIO(git(t, "archive", t["base"]))) as tar:
        for f in tar:
            if (
                not f.isfile()
                or not f.name.endswith(".py")
                or f.size > 500000
                or re.search(r"(^|/)(test|example|doc|bench|setup|conftest)", f.name)
            ):
                continue
            try:
                tree = ast.parse(tar.extractfile(f).read())
            except (SyntaxError, ValueError):
                continue
            for n in ast.walk(tree):
                if (
                    isinstance(n, ast.FunctionDef)
                    and n.end_lineno - n.lineno <= 110
                    and not n.decorator_list
                ):
                    docs.append((n.name, f.name, n.lineno, words(ast.unparse(n))))
    q = words(t["title"])
    freq = collections.Counter(w for *_, ws in docs for w in ws & q)

    def score(row):
        name, path, line, ws = row
        return sum(
            (1 + math.log((1 + len(docs)) / (1 + freq[w])))
            * (1 + 3 * (w in words(name)) + 0.5 * (w in words(path)))
            / (1 + len(ws) / 120)
            for w in ws & q
        )

    if docs:
        best = max(docs, key=score)
        if score(best) > 0:
            return dict(
                t, name=best[0], path=best[1], line=best[2], score=round(score(best), 4)
            )


def mine(p):
    repo = p.name.replace("--", "/")
    log = git(
        dict(repo=repo),
        "log",
        "-250",
        "--no-merges",
        "--format=@@%H %P %s",
        "--name-only",
    ).decode(errors="replace")
    out = []
    for entry in log.split("@@")[1:]:
        h, *paths = entry.splitlines()
        if not re.match(r"\w{40} \w{40} ", h):
            continue
        fix, base, title = h.split(" ", 2)
        if not re.search(
            r"\b(?:fix|correct|bug|wrong|handle|fail|invalid)", title, re.I
        ) or re.search(
            "secur|exploit|CVE|XSS|inject|password|crypto|auth|cookie|traversal|bypass|secret|signat|shell|unsafe|token|vulnerab|sanitiz|ssl|hash|proxy|escape|typo|typing|lint|pre-commit|docstring|ruff|flake|mypy|deprecat|workflow|release|type hint|^test|^doc",
            title,
            re.I,
        ):
            continue
        py = [x for x in paths if x.endswith(".py")]
        tests = [
            x
            for x in py
            if re.fullmatch(r"[\w./-]+", x)
            and re.match("test.*|.*_test.py$", Path(x).name)
        ]
        if not tests or len(py) <= len(tests) or len(py) > 10:
            continue
        t = localize(dict(repo=repo, base=base, title=title))
        if t:
            out.append(dict(t, fix=fix, tests=tests))
        if len(out) >= 6:
            break
    out.sort(key=lambda x: -x["score"])
    (root / (p.name + ".pool")).write_bytes(encode(out))
    for t in out[:2]:
        print(repo, t["name"], t["title"][:78], flush=True)


if __name__ == "__main__":
    with cf.ThreadPoolExecutor(4) as pool:
        list(
            pool.map(
                mine,
                [
                    p
                    for p in sorted((root / "repos").iterdir())
                    if not (root / (p.name + ".pool")).exists()
                    and subprocess.run(
                        ["git", "-C", p, "rev-parse", "--verify", "-q", "HEAD"],
                        capture_output=True,
                    ).returncode
                    == 0
                ],
            )
        )
