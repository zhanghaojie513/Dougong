"""Publish the final three verifier programs and replay them without API credentials."""

from consensus import *


def validate(write):
    ledger = read(report / "audit.json")
    path = report / "programs.json"
    if write:
        archive = []
        for i in range(3):
            group = []
            for method in ["rebuild", "recheck0", "recheck1"]:
                k = f"{i}-{method}-0"
                response = read(run / (k + ".json"))
                check(
                    digest(response) == ledger["extra"][k]["response"], "response drift"
                )
                group.append(response)
            archive.append(group)
        pin(path, archive, True)
    for i, group in enumerate(read(path)):
        src = source(tasks[i], tasks[i]["base"])
        for item, method in zip(
            group, ["rebuild", "recheck0", "recheck1"], strict=True
        ):
            check(
                digest(item) == ledger["extra"][f"{i}-{method}-0"]["response"],
                "receipt",
            )

        def extract(item):
            text = item["text"].strip()
            return (
                text.partition("\n")[2][:-3].strip()
                if text.startswith("```") and text.endswith("```")
                else text
            )

        tests = witnesses(
            src,
            [evidence(src, extract(group[0]))],
            [candidate(src, extract(r)) for r in group[1:]],
        )
        row = next(
            x for x in ledger["programs"] if x["index"] == i and x["stage"] == "rebuilt"
        )
        check(len(tests) == row["examples"], "count")
        if tests:
            truth = source(tasks[i], read(home / "blind.json")[i]["fix"])
            check(passes(truth, tests) == row["oracleMatches"], "historical agreement")
        print(tasks[i]["repo"], len(tests), row["oracleMatches"])


if __name__ == "__main__":
    validate("--record" in sys.argv)
