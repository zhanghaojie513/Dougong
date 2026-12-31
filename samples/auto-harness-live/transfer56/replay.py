"""Offline paired dispatch. Read only control outcomes until the decision sequence is fixed."""

from second import *


def replay(tasks):
    outputs = []
    with tempfile.TemporaryDirectory(dir=root) as directory:
        for i, t in enumerate(tasks):
            path = Path(directory) / "experience.json"
            history = read(path) if path.exists() else []
            d = run_dir(t)
            family = t["repo"].split("/")[0].lower()
            if i < 18:
                ev = read(d / "measure")
                mode = sdk(
                    directory,
                    dict(
                        family=family,
                        first=ev["first"],
                        second=ev["second"],
                        target=digest(t),
                    ),
                )["mode"]
            else:
                mode = choose(history, family)
            arm = "direct" if mode == "baseline" else mode
            bill = read(d / (arm + ".bill"))
            check(digest(payload(t, mode)) == bill["intent"], "intent")
            runs = []
            if read(d / (arm + ".outcome")):
                code = patch(t, "edit", read(d / (arm + ".response")))
                old = read(d / "old")
                other = simplify(exact(t, code))
                check(other == read(d / (arm + ".outcome")), "control replay")
                # Each archived dictionary was already checked against two executions.
                runs = list(
                    map(
                        observations,
                        [old, simplify(exact(t)), read(d / (arm + ".outcome")), other],
                    )
                )
            outcome = sdk(
                directory,
                dict(
                    family=family,
                    id=t["base"],
                    mode=mode,
                    tokens=bill["input"] + bill["output"],
                    units=len(src(t)),
                    runs=runs,
                ),
            )
            outputs.append(
                dict(
                    base=t["base"],
                    mode=mode,
                    response=bill["receipt"],
                    state=outcome["state"],
                )
            )
            print(t["repo"], mode, flush=True)
    return outputs


if __name__ == "__main__":
    tasks = read(folder / "tasks.json") + read(folder / "additional.json")
    rows = replay(tasks)
    pin(
        folder.parents[2] / "docs/auto-harness-history/study-56/replay.json", rows, True
    )
