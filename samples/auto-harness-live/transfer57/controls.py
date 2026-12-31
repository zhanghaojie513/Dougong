"""Calibration on old snapshots only. No model calls or historical repair credit."""

from causal import *


def control(t):
    d = job(t)
    p = read(d / "surface")
    index = {s["key"]: s for s in p["slots"]}
    old = read(d / "before")["tests"]
    record = dict(base=t["base"], applied=False)
    for edge in p["links"]:
        if not cross(edge):
            continue
        slots = [index[k] for k in edge]
        try:
            edits = []
            for i, s in enumerate(slots):
                text = s["text"]
                column = ast.parse(text).body[0].body[0].col_offset
                edits.append(
                    dict(id=i, old=text, new=text + "\n" + " " * column + "pass")
                )
            benign = modified(t, slots, edits)
            negative = {k: v for s in slots for k, v in suppress(t, s).items()}
            check(len(benign) == len(negative) == 2, "files")
            preserved = execute(t, benign)["tests"] == old
        except (ValueError, KeyError, SyntaxError, subprocess.SubprocessError):
            continue
        record.update(applied=True, preserved=preserved, edge=digest(edge), lost=None)
        try:
            tests = execute(t, negative)["tests"]
            record.update(
                lost=sum(
                    v == "passed" and tests.get(k) == "failed" for k, v in old.items()
                )
            )
        except (ValueError, KeyError, SyntaxError, subprocess.SubprocessError):
            pass
        break
    print(t["repo"], record, flush=True)
    return record


if __name__ == "__main__":
    with cf.ThreadPoolExecutor(3) as pool:
        records = list(pool.map(control, read(folder / "tasks.json")))
    (folder.parents[2] / "docs/auto-harness-history/study-57").mkdir(
        parents=True, exist_ok=True
    )
    pin(
        folder.parents[2] / "docs/auto-harness-history/study-57/controls.json",
        records,
        True,
    )
