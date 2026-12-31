"""Read-only replay. Keep the historical binary isolated from the current SDK build."""

import trial
from base import root, read, report, pin, sys, digest, hashlib
from supplemental import assess


def main(record):
    current = trial.dll
    trial.dll = root / "frozen/net11.0/auto-harness-live.dll"
    from audit import summarize

    summarize(False)
    pin(report / "supplemental.json", [assess(i) for i in (1, 4)], False)
    trial.dll = current
    data = read(report / "audit.json")
    choices = [trial.choose(g["history"]) for g in data["history"]]
    print("Current routes", choices)
    pin(
        report / "guard.json",
        dict(
            history=digest(data["history"]),
            routes=choices,
            learner=hashlib.sha256(
                (
                    trial.home.parents[2]
                    / "src/Dougong.Evolution/RepositorySolverPortfolio.cs"
                ).read_bytes()
            ).hexdigest(),
        ),
        record,
    )


if __name__ == "__main__":
    main("--record" in sys.argv)
