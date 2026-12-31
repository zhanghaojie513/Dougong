"""Post-hoc parent-only audit. No test overlays and no access to blind scores."""

from experiment import *


def additional(t):
    result = dict(repo=t["repo"], attempts=0, arms={})
    for path in rank(t):
        if path in t["suite"]:
            continue
        if result["attempts"] == 4:
            break
        result["attempts"] += 1
        task = dict(t, suite=[path])
        try:
            original = observe(task)
        except (ValueError, subprocess.SubprocessError):
            continue
        covered = {k for k in original["calls"] if original["tests"].get(k) == "passed"}
        if not covered:
            continue
        unique = {loc for k in covered for loc in original["calls"][k]} - {
            loc for locations in base(t)["calls"].values() for loc in locations
        }
        result.update(path=path, covered=len(covered), newLocations=len(unique))
        for arm in ["edit", "context", "online"]:
            stem = root / arm / t["base"]
            change = patch(t, "edit", read(stem.with_suffix(".response")))
            if change is None:
                continue
            check(digest(change) == read(stem.with_suffix(".row"))["patch"], "frozen")
            try:
                updated = observe(task, change)
                result["arms"][arm] = dict(
                    lost=sum(
                        updated["tests"].get(k) != "passed" or k not in updated["calls"]
                        for k in covered
                    )
                )
            except (ValueError, subprocess.SubprocessError):
                result["arms"][arm] = dict(error=True)
        break
    print(result, flush=True)
    return result


if __name__ == "__main__":
    with cf.ThreadPoolExecutor(4) as pool:
        pin(root / "callers", list(pool.map(additional, tasks)), True)
