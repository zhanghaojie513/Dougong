from catalog import *
import io, tarfile


def cloud(repo):
    rev = git(repo, "rev-parse", "HEAD").decode().strip()
    rows = []
    with tarfile.open(fileobj=io.BytesIO(git(repo, "archive", rev, "l10n"))) as files:
        for member in files:
            if not member.name.endswith(".json"):
                continue
            data = files.extractfile(member).read()
            for x, y in json.loads(data)["translations"].items():
                if (
                    not isinstance(y, str)
                    or "{" not in x
                    or max(len(x), len(y)) > 300
                    or not style(x)
                ):
                    continue
                if (
                    tokens(x) == tokens(y)
                    or not tokens(y)
                    or any(c in literal(y) for c in "{}%")
                ):
                    continue
                if not all(re.fullmatch(r"\{[\w -]{1,60}\}", v) for v in tokens(y)):
                    continue
                if fault(x, y):
                    rows.append(
                        dict(
                            repo=repo,
                            commit=rev,
                            path=member.name,
                            blob=sha(data),
                            key=["translations", x],
                            double=False,
                            source=x,
                            before=y,
                            error=fault(x, y),
                        )
                    )
    return rows


if __name__ == "__main__":
    for p in sorted((root / "repos").glob("nextcloud--*")):
        rows = cloud(p.name.replace("--", "/"))
        print(
            p.name,
            len(rows),
            [(tokens(r["source"]), tokens(r["before"])) for r in rows[:4]],
        )
        (root / "candidates" / p.name).write_bytes(enc(rows))
