from common import *
import time

holdout = os.getenv("CONTRACT_HOLDOUT") == "1"
study = root / ("holdout" if holdout else "study")
study.mkdir(exist_ok=True)


def call(t, arm, payload, live):
    stem = t["base"][:12] + "-" + arm
    bills = []
    for i in range(3):
        p = study / (stem + str(i) + ".json")
        start = p.with_suffix(".start")
        if live and not start.exists():
            pin(start, digest(payload), True)
            pin(p, send(models[1], payload), True)
        pin(start, digest(payload), False)
        r = read(p)
        bills.append(
            dict(
                id=p.stem,
                request=read(start),
                response=digest(r),
                **{k: v for k, v in r.items() if k != "text"}
            )
        )
        print(p.stem, r.get("output"), r.get("error"), r.get("status"), flush=True)
        if not r.get("error"):
            break
        if live:
            time.sleep(3 * (i + 1))
    return r, bills


def solve(t, arm, mode, live):
    r, b = call(t, arm, request(t, mode), live)
    return patch(t, mode, r), b


if __name__ == "__main__":
    for key in sys.argv[1:]:
        t = read(Path(key + ".task"))
        for m in ["edit", "whole"]:
            solve(t, m, m, True)
