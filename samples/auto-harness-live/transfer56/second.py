"""A separate experiment using only previous online observations, with per-patch rejection."""

from live56 import *


def choose(history, family):
    rows = [
        dict(
            Family=x["family"],
            Solver=("direct" if x["strategy"] == "baseline" else x["strategy"]),
            Tokens=x["candidateTokens"] + x["learningTokens"],
            Retained=x["state"] == 1,
        )
        for x in history
    ]
    data = dict(family=family, solvers=["direct", "brief"], history=rows)
    return (
        subprocess.check_output([exe, "repository-dispatch"], input=encode(data))
        .decode()
        .strip()
    )


def adapt(tasks):
    seed = read(root / "receipts")
    with tempfile.TemporaryDirectory(dir=root) as directory:
        for t in tasks:
            d = run_dir(t)
            family = t["repo"].split("/")[0].lower()
            prev = Path(directory) / "experience.json"
            history = seed + (read(prev) if prev.exists() else [])
            mode = choose(history, family)
            check(mode in ("direct", "brief"), "dispatch")
            choice = dict(mode=mode, history=digest(history))
            pin(d / "choice", choice, "--live" in sys.argv)
            row, result = ask(t, "online", mode)
            if row["error"]:
                continue
            runs = []
            if result:
                old = simplify(exact(t))
                check(old == read(d / "old"), "old drift")
                code = patch(t, "edit", read(d / "online.response"))
                other = simplify(exact(t, code))
                runs = list(map(observations, [old, read(d / "old"), result, other]))
            verdict = sdk(
                directory,
                dict(
                    family=family,
                    id=t["base"],
                    mode=mode,
                    tokens=row["input"] + row["output"],
                    units=len(src(t)),
                    runs=runs,
                ),
            )
            pin(d / "verdict", verdict, "--live" in sys.argv)
        pin(
            root / "additional.receipts",
            read(Path(directory) / "experience.json"),
            "--live" in sys.argv,
        )


if __name__ == "__main__":
    tasks = read(folder / "additional.json")
    check(all((run_dir(t) / "measure").exists() for t in tasks), "measurement")
    if sys.argv[1] == "online":
        adapt(tasks)
    else:
        check(sys.argv[1] in modes[:2], "mode")
        control(tasks, sys.argv[1])
