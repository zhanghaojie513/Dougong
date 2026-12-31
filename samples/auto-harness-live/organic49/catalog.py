"""Discover reproducible formatting defects from tracked catalogues. No later revision needed."""

from pathlib import Path
import hashlib, json, os, re, sys, subprocess, string, collections

home = Path(__file__).resolve().parent
project = home.parents[2]
root = project / "artifacts/transfer49"
output = project / "docs/auto-harness-history/study-49"
sys.path.insert(0, str(root / "deps"))
import polib


def enc(x):
    return json.dumps(
        x, sort_keys=True, ensure_ascii=True, separators=(",", ":"), allow_nan=False
    ).encode()


def sha(x):
    return hashlib.sha256(x).hexdigest()


def read(p):
    return json.loads(p.read_bytes())


def check(ok, msg):
    if not ok:
        raise ValueError(msg)


def pin(p, x, write):
    if write and not p.exists():
        with p.open("xb") as f:
            f.write(enc(x))
    check(p.read_bytes() == enc(x), p.name)


def local(repo):
    path = repo.replace("/", "--")
    return next(
        p / path
        for p in (root / "repos", root.parent / "transfer47/repos")
        if (p / path / ".git").is_dir()
    )


def git(repo, *args):
    return subprocess.check_output(
        ["git", "-C", local(repo), *args],
        env={"HOME": "/var/empty", "PATH": os.environ["PATH"]},
        stderr=subprocess.DEVNULL,
    )


def entries(raw):
    s = raw.decode("utf-8-sig")
    check(s.lstrip().startswith(("#", "msgid ")) and "\x00" not in s, "catalogue")
    return polib.pofile(s, encoding="utf-8", wrapwidth=0)


# Restrict the evaluator to direct string fields. Never traverse objects or interpret widths.
field = re.compile(r"\{[^{}\r\n]{0,60}\}|%\([^()\r\n]{1,60}\)s")
safe = re.compile(r"(?:[A-Za-z_][A-Za-z_0-9]*|[0-9]{1,2})")


def tokens(text):
    return [m.group() for m in field.finditer(text)]


def literal(text):
    return field.sub("\x00", text)


def style(src):
    fs = tokens(src)
    if not 1 <= len(fs) <= 6 or len(set(fs)) != len(fs):
        return None
    if any(c in literal(src) for c in "{}%"):
        return None
    if all(f.startswith("{") and safe.fullmatch(f[1:-1]) for f in fs):
        return "brace"
    if all(f.startswith("%") and safe.fullmatch(f[2:-2]) for f in fs):
        return "percent"


def render(src, text, seed):
    kind = style(src)
    if not kind or any(c in literal(text) for c in "{}%"):
        raise ValueError("grammar")
    args = [""] * (
        1 + max((int(f[1:-1]) for f in tokens(src) if f[1:-1].isdecimal()), default=-1)
    )
    named = {}
    for j, f in enumerate(tokens(src)):
        val = "⟦" + sha(enc([seed, j]))[:20] + "⟧"
        key = f[1:-1] if kind == "brace" else f[2:-2]
        if key.isdecimal() and kind == "brace":
            args[int(key)] = val
        else:
            named[key] = val
    for f in tokens(text):
        if f.startswith("{") and not re.fullmatch(r"\{[\w -]{0,60}\}", f):
            raise ValueError("unsafe field")
    return text.format(*args, **named) if kind == "brace" else text % named


def fault(src, text):
    try:
        want = render(src, src, 0)
        got = render(src, text, 0)
        markers = lambda s: sorted(re.findall(r"⟦[0-9a-f]{20}⟧", s))
        if markers(want) != markers(got):
            return "argument mismatch"
    except (ValueError, KeyError, IndexError, TypeError, OverflowError) as ex:
        return type(ex).__name__
    return None


def scan(repo, commit):
    check(
        git(repo, "remote", "get-url", "origin").decode().strip().lower()
        == ("https://github.com/" + repo + ".git").lower(),
        "remote",
    )
    paths = [
        p
        for p in git(repo, "ls-tree", "-r", "--name-only", commit).decode().splitlines()
        if p.endswith(".po")
        and not re.search(
            r"(^|/)(test[s]?|docs?|vendor|fixtures?|samples?|examples?)/", p, re.I
        )
    ]
    result = []
    for p in paths:
        raw = git(repo, "show", commit + ":" + p)
        if len(raw) > 6000000:
            continue
        try:
            catalogue = entries(raw)
        except Exception:
            continue
        for e in catalogue:
            x, y = e.msgid, e.msgstr
            if (
                not y
                or not x
                or e.obsolete
                or e.fuzzy
                or e.msgid_plural
                or max(len(x), len(y)) > 300
            ):
                continue
            if not style(x) or len(tokens(x)) != len(tokens(y)) or not tokens(y):
                continue
            if any(c in literal(y) for c in "{}%") or any(
                c in x + y for c in ["\x00", "⟦", "⟧"]
            ):
                continue
            if not all(
                re.fullmatch(r"\{[\w -]{0,60}\}|%\([\w -]{1,60}\)s", v)
                for v in tokens(y)
            ):
                continue
            if tokens(x) == tokens(y):
                continue
            error = fault(x, y)
            if error:
                result.append(
                    dict(
                        repo=repo,
                        commit=commit,
                        path=p,
                        blob=sha(raw),
                        context=e.msgctxt,
                        source=x,
                        before=y,
                        flags=e.flags,
                        error=error,
                    )
                )
    return result


if __name__ == "__main__":
    import concurrent.futures

    dest = root / "candidates"
    dest.mkdir(exist_ok=True)

    def collect(repo):
        try:
            name = repo.replace("--", "/")
            path = dest / repo
            if path.exists():
                return
            rev = git(name, "rev-parse", "HEAD").decode().strip()
            rows = scan(name, rev)
            pin(path, rows, True)
            print(name, len(rows), flush=True)
        except Exception as ex:
            print(repo, type(ex).__name__, flush=True)

    with concurrent.futures.ThreadPoolExecutor(5) as pool:
        list(pool.map(collect, sys.argv[1:]))
