"""Rebuild every decision using the original online outcomes, without reading blind scores."""

from second import *


def audit(tasks, extra):
    receipts = read(root / "receipts")
    later = read(root / "additional.receipts")
    with tempfile.TemporaryDirectory(dir=root) as directory:
        for t, r in zip(tasks, receipts, strict=True):
            d = run_dir(t)
            info = read(d / "measure")
            body = dict(
                family=t["repo"].split("/")[0].lower(),
                target=digest(t),
                first=info["first"],
                second=info["second"],
            )
            check(sdk(directory, body) == read(d / "choice"), "early choice")
            old = read(d / "old")
            local = read(d / "online.outcome")
            runs = list(map(observations, [old, old, local, local])) if local else []
            verdict = sdk(
                directory,
                dict(
                    family=body["family"],
                    id=t["base"],
                    mode=read(d / "choice")["mode"],
                    tokens=r["candidateTokens"],
                    units=len(src(t)),
                    runs=runs,
                ),
            )
            check(verdict == read(d / "verdict"), "verdict")
        check(read(Path(directory) / "experience.json") == receipts, "ledger")
    for i, t in enumerate(extra):
        history = receipts + later[:i]
        decision = read(run_dir(t) / "choice")
        mode = choose(history, t["repo"].split("/")[0].lower())
        check(decision == dict(mode=mode, history=digest(history)), "extension history")
    print("verified decisions", len(tasks) + len(extra))


if __name__ == "__main__":
    audit(read(folder / "tasks.json"), read(folder / "additional.json"))
