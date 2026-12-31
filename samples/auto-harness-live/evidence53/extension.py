"""Continue the original online trajectory on a separate, larger dependency set."""

import grade as grading_module, trial as dispatch_module
from trial import *
from discover import rank


def extend(live):
    pin(root / "verified.seal", seal(), False)
    extra = root / "extra"
    harness.root = extra
    dispatch_module.out = grading_module.out = extra / "live"
    dispatch_module.out.mkdir(exist_ok=True)
    hist = [
        read(out / (t["base"][:12] + "-online.row")) for t in read(here / "tasks.json")
    ]
    tasks = read(here / "extra.json")
    for t in tasks:
        source = {k: t[k] for k in ("repo", "base", "title")}
        check(
            localize(source) == {k: v for k, v in t.items() if k != "suite"},
            "localization",
        )
        check(list(rank(t)) == t["suite"], "all tests")
        pin(dispatch_module.out / (t["base"][:12] + ".parent"), observe(t), live)
        with cf.ThreadPoolExecutor(3) as pool:
            rows = list(
                pool.map(
                    lambda a: play(t, a, hist if a == "online" else [], live),
                    ["online", *arms],
                )
            )
        hist.append(rows[0])
    pin(
        extra / "seal",
        dict(
            prior=digest(read(root / "verified.seal")),
            current=dispatch_module.seal(),
            extra={
                n: digest((here / n).read_bytes().hex())
                for n in ["extra.json", "extra-blind.json", "extension.py"]
            },
        ),
        live,
    )
    scores = list(
        map(grading_module.grade, zip(tasks, read(here / "extra-blind.json"), strict=True))
    )
    pin(extra / "scores", scores, True)


if __name__ == "__main__":
    extend("--live" in sys.argv)
