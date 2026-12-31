"""SDK dispatch over actual candidate executions. Never read control or grading files."""

from experiment import *

exe = folder.parent / "bin/Release/net11.0/auto-harness-live"


def invoke(directory, body):
    return json.loads(
        subprocess.check_output([exe, "runtime54", directory], input=encode(body))
    )


def family(t):
    return t["repo"].split("/")[0].lower()


def observations(result):
    return [
        dict(Test=k, Outcome=v, Covered=k in result["calls"])
        for k, v in sorted(result["tests"].items())
    ]


def sequential():
    with tempfile.TemporaryDirectory(dir=root) as memory:
        for t in tasks:
            key = t["base"]
            decision = invoke(memory, dict(family=family(t)))
            pin(root / (key + ".decision"), decision, live)
            row = play(t, "online", decision["mode"])
            result = read(root / "online" / (key + ".execution"))
            # Check the archived observations against fresh, independent sandbox replays.
            runs = []
            if result:
                a, b = observations(base(t)), observations(result)
                change = patch(t, "edit", read(root / "online" / (key + ".response")))
                check(change and digest(change) == row["patch"], "candidate")
                second = observations(run(t))
                replay = observations(run(t, change))
                check(second == a and replay == b, "unstable replay")
                runs = [a, second, b, replay]
            record = invoke(
                memory,
                dict(
                    family=family(t),
                    id=key,
                    mode=row["mode"],
                    tokens=row["tokens"],
                    size=len(src(t)),
                    observations=runs,
                ),
            )
            pin(root / (key + ".verdict"), record, live)
            print(record, flush=True)
        pin(root / "receipts15", read(Path(memory) / "experience.json"), live)


if __name__ == "__main__":
    sequential()
