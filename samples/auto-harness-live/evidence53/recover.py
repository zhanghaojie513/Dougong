"""Rebuild the localization and coverage decisions from parent snapshots."""

from mine import *


def recover(t):
    source = {k: t[k] for k in ("repo", "base", "title")}
    localized = localize(source)
    check(
        localized == {k: v for k, v in t.items() if k not in ("suite", "attempts")},
        "localization",
    )
    evidence = discover(localized, limit=3)
    check(
        evidence
        and evidence == t["attempts"][-1][1]
        and [evidence["path"]] == t["suite"],
        "coverage",
    )
    print(t["repo"], evidence["covered"], flush=True)


if __name__ == "__main__":
    with cf.ThreadPoolExecutor(3) as pool:
        list(pool.map(recover, read(here / "tasks.json")))
