from live52 import *
from evaluate import sdk, obs, dll

development = read(here / "tasks.json")
tasks = read(here / "holdout.json") if holdout else development
modes = ["edit", "whole"]


def pair(t, suffix, change, live):
    p = study / (t["base"][:12] + suffix + ".runs")
    if not p.exists() and live:
        try:
            result = [run(t, change), run(t, change)]
        except (ValueError, subprocess.SubprocessError):
            result = []
        pin(p, result, True)
    return read(p)


def evaluate_arm(t, arm, mode, live):
    before = pair(t, "parent", None, live)
    check(before and obs(before[0]) == obs(before[1]), "unstable original")
    change, bills = solve(t, arm, mode, live)
    after = pair(t, arm, change, live) if change else []
    retained = bool(after and sdk(runs=list(map(obs, before + after)))["Preserved"])
    regressed = []
    if after and obs(after[0]) == obs(after[1]):
        regressed = sorted(
            k
            for k, v in before[0]["tests"].items()
            if v == "passed" and after[0]["tests"].get(k) == "failed"
        )
    result = dict(
        arm=arm,
        mode=mode,
        retained=retained,
        regressed=regressed,
        bills=bills,
        patch=digest(change),
        valid=bool(after),
    )
    pin(study / (t["base"][:12] + arm + ".result"), result, live)
    print(t["repo"], arm, mode, retained, len(regressed), flush=True)
    return result


def choose(t, history):
    return (
        subprocess.check_output(
            ["dotnet", dll, "repository-dispatch"],
            input=encode(dict(family=t["repo"], history=history, solvers=modes)),
        )
        .decode()
        .strip()
    )


def loop(live, adaptive):
    history = []
    if holdout:
        for old in development:
            prev = read(root / "study" / (old["base"][:12] + "adaptive.result"))
            tokens = (
                sum(b["input"] + b["output"] for b in prev["bills"])
                if all("output" in b for b in prev["bills"])
                else None
            )
            history.append(
                dict(
                    Family=old["repo"],
                    Solver=prev["mode"],
                    Tokens=tokens,
                    Retained=prev["retained"],
                )
            )
    for t in tasks:
        if adaptive:
            mode = choose(t, history)
            pin(
                study / (t["base"][:12] + ".choice"),
                dict(mode=mode, history=history),
                live,
            )
            r = evaluate_arm(t, "adaptive", mode, live)
            tokens = (
                sum(b["input"] + b["output"] for b in r["bills"])
                if all("output" in b for b in r["bills"])
                else None
            )
            history.append(
                dict(
                    Family=t["repo"], Solver=mode, Tokens=tokens, Retained=r["retained"]
                )
            )
        else:
            for mode in modes:
                evaluate_arm(t, mode, mode, live)


if __name__ == "__main__":
    loop("--live" in sys.argv, "--adaptive" in sys.argv)
