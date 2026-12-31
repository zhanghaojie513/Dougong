"""Post-score checks. No observations here enter dispatch."""

from trial import *
from contracts import assertions


def summarize(row):
    t = dict(repo=row["repo"])
    h, path = row["commit"], row["path"]
    old, new = [assertions(git(t, "show", rev + ":" + path)) for rev in (h + "^", h)]
    actual = {digest(k) for k in old.keys() & new.keys() if old[k] != new[k]}
    shared = {digest(k) for k in old.keys() & new.keys()}
    shown = set(row["shown"])
    pred = set(row["predicted"] or [])
    return dict(
        repo=row["repo"],
        commit=h,
        path=path,
        tokens=row["tokens"],
        response=row["response"],
        abstained=row["predicted"] is None,
        comparable=len(shared),
        shown=len(shown & shared),
        positive=len(actual),
        retrieved=len(actual & shown),
        tp=len(pred & actual),
        fp=len((pred & shared) - actual),
        unresolved=len(pred - shared),
    )


def verify_target(args):
    t, b, r = args
    check(t["base"] == b["base"] and t["repo"] == r["repo"], "order")
    oldpaths = set(
        git(t, "ls-tree", "-r", "--name-only", t["base"]).decode().splitlines()
    )
    paths = [p for p in b["tests"] if p in oldpaths]
    baseline = observe(dict(t, suite=paths))["tests"] if paths else {}
    old_failures = [k for k in r["failures"] if baseline.get(k) == "failed"]
    forecast = read(root / (t["repo"].replace("/", "--") + ".forecast"))
    matches = []
    for p in set(t["suite"]) & set(b["tests"]):
        for k, v in assertions(git(t, "show", b["fix"] + ":" + p)).items():
            item = forecast.get(digest([p, k]))
            if item:
                matches.append([item[0] != v, item[1]])
    return dict(
        repo=t["repo"],
        preexisting=old_failures,
        comparable=len(matches),
        changed=sum(y for y, _ in matches),
        flags=sum(x for _, x in matches),
        tp=sum(y and x for y, x in matches),
    )


if __name__ == "__main__":
    pin(root / "verified.seal", seal(), False)
    stats = [summarize(row) for row in read(root / "reviews")]
    for repo in sorted({r["repo"] for r in stats}):
        print(
            repo,
            {
                k: sum(r[k] for r in stats if r["repo"] == repo)
                for k in [
                    "tokens",
                    "comparable",
                    "shown",
                    "positive",
                    "retrieved",
                    "tp",
                    "fp",
                    "unresolved",
                    "abstained",
                ]
            },
            flush=True,
        )
    with cf.ThreadPoolExecutor(3) as pool:
        audit = list(
            pool.map(
                verify_target,
                zip(
                    read(here / "tasks.json"),
                    read(here / "blind.json"),
                    read(
                        root / ("scores" if (root / "scores").exists() else "corrected")
                    ),
                    strict=True,
                ),
            )
        )
    print(audit)
    pin(root / "audit", dict(review=stats, targets=audit), True)
