"""Offline reconstruction of choices, billed usage and test verdicts. No model calls."""

from online import *


def audit():
    report = {}
    total = 0
    tasks = read(home / ("tasks.json" if batch == "study" else "transfer.json"))
    seal = read(study / "seal")
    check(
        seal == {p.name: digest(read(p)) for p in study.iterdir() if p.name != "seal"},
        "receipt mismatch",
    )
    history = []
    if batch == "transfer":
        from transfer import prior

        history = prior()
    for i, t in enumerate(tasks):
        stem = t["base"][:10]
        choice = read(study / (stem + ".choice"))
        decision = {k: choice[k] for k in ["family", "history", "debt", "remaining"]}
        check(
            decision
            == dict(
                family=t["repo"],
                history=history,
                debt=0,
                remaining=len(tasks) - i if batch == "study" else 1,
            ),
            "lookahead",
        )
        check(choice["mode"] == ("edit" if sdk(**decision) else "whole"), "selection")
        originals = read(study / (stem + ".base"))
        values = {}
        for arm in ["whole", "edit", "adaptive"]:
            key = stem + "-" + arm
            row = read(study / (key + ".eval"))
            mode = choice["mode"] if arm == "adaptive" else arm
            check(row["mode"] == mode and row["arm"] == arm, "mode")
            receipts = [read(p) for p in sorted(study.glob(key + "-*.json"))]
            payload = request(
                t, mode, context(t, *originals) if arm == "adaptive" else None
            )
            for n in range(len(receipts)):
                check(
                    read(study / (key + "-" + str(n) + ".start")) == digest(payload),
                    "request mismatch",
                )
            total += len(receipts)
            check(
                receipts
                and all(r.get("model") == models[1] or "error" in r for r in receipts),
                "provider",
            )
            check(
                row["unknown"] == sum("output" not in r for r in receipts), "metering"
            )
            check(
                row["tokens"]
                == sum(r.get("input", 0) + r.get("output", 0) for r in receipts),
                "charge",
            )
            check(
                digest(patch(t, mode, receipts[-1])) == row["patch"], "patch mismatch"
            )
            path = study / (key + ".test")
            expected = (
                sdk(runs=list(map(obs, originals + read(path))))
                if path.exists()
                else dict(Preserved=False, Recovered=[])
            )
            check(all(row[k] == v for k, v in expected.items()), "verdict")
            values[arm] = row
            stats = report.setdefault(arm, [0, 0, 0, 0])
            for j, n in enumerate(
                (
                    row["tokens"],
                    row["unknown"],
                    int(row["Preserved"]),
                    len(row["Recovered"]),
                )
            ):
                stats[j] += n
        d, e = values["whole"], values["edit"]
        if batch == "study" and not d["unknown"] + e["unknown"]:
            history.append(
                dict(
                    Family=t["repo"],
                    DirectTokens=d["tokens"],
                    AlternativeTokens=e["tokens"],
                    DirectPreserved=d["Preserved"],
                    AlternativePreserved=e["Preserved"],
                )
            )
    check(
        total == len(list(study.glob("*.json"))) == len(list(study.glob("*.start"))),
        "incomplete ledger",
    )
    print(batch, total, report)


if __name__ == "__main__":
    audit()
