"""Repeat without assertion rewriting to exclude pytest's failure formatting calls."""

from delta import *


def replay(t):
    p = dict(t, plain_assertions=True)
    d = job(t)
    try:
        trace = capture(p)
        if (d / "sdk.answer").exists():
            delta, methods = corrected(t, "lines", read(d / "sdk.answer"))
            ordinary = read(d / "before")
            selected = {s["key"] for s in surface(t, "graph")}
            a, b = stable_run(p, delta)
            restored = run(p, origins=True)
            pin(
                d / "plainpatch",
                [observe(t, x, ordinary, selected) for x in [a, b, restored]],
                True,
            )
    except (ValueError, KeyError, subprocess.SubprocessError) as ex:
        print(t["repo"], str(ex)[:75], flush=True)


if __name__ == "__main__":
    with cf.ThreadPoolExecutor(3) as pool:
        list(pool.map(replay, read(folder / "tasks.json")))
