"""Each route only sees its own previous parent-replay outcomes."""

from generate import *

exe = folder.parent / "bin/Release/net11.0/auto-harness-live"


def choose(t, history):
    data = dict(
        family=t["repo"].split("/")[0].lower(), solvers=modes[:2], history=history
    )
    result = (
        subprocess.check_output([exe, "repository-dispatch"], input=encode(data))
        .decode()
        .strip()
    )
    check(result in modes[:2], "solver")
    return result


def sequential(fixed):
    history = []
    records = []
    for t in read(folder / "tasks.json"):
        d = job(t)
        mode = choose(t, history)
        intent = dict(mode=mode, history=digest(history))
        arm = mode if fixed else "online"
        if fixed:
            r = read(d / (mode + ".row"))
        else:
            pin(d / "choice", intent, True)
            r = evaluate(t, arm, mode)
        check(r["mode"] == mode and r["request"] == digest(payload(t, mode)), "route")
        records.append(dict(**intent, response=r["response"]))
        history.append(
            dict(
                Family=t["repo"].split("/")[0].lower(),
                Solver=mode,
                Tokens=r["input"] + r["output"],
                Retained=r["retained"],
            )
        )
    pin(root / ("paired" if fixed else "online"), records, True)


if __name__ == "__main__":
    sequential("--fixed" in sys.argv)
