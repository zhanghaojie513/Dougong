"""Build ordered sandbox transcripts for the SDK from the earlier snapshot only."""

from parent55 import *


def transcripts(item):
    if not item["checks"]:
        return []
    t = next(t for t in tasks if t["repo"] == item["repo"])
    p = {k: t[k] for k in ("repo", "suite", "name", "line", "path")}
    p["base"] = item["snapshot"]
    old = run(p)
    passing = {
        tuple(k.split("::")[-2:]) for k, v in old["tests"].items() if v == "passed"
    }
    suite = p["suite"][0]
    pair, seed, body = next(mine(git(p, "show", p["base"] + ":" + suite), passing))
    relation = digest([pair, body, seed.hex() if isinstance(seed, bytes) else seed])
    checks = {suite + "::test_roundtrip_" + str(i) for i in sizes}
    check(not checks.intersection(old["tests"]), "name collision")
    tests = "\n".join(
        f"def test_roundtrip_{i}():\n    sample = ({seed!r} * {i//len(seed)+1})[:{i}]\n"
        + textwrap.indent(body, "    ")
        for i in sizes
    )

    def replay(code):
        r = run(p, code, extra_tests=tests)
        check(r["tests"].keys() == old["tests"].keys() | checks, "missing")
        events = []
        for k, v in r["tests"].items():
            hit = any(f[:3] == [p["path"], p["name"], p["line"]] for f in r["trace"][k])
            events.append(
                dict(
                    Id=k,
                    Outcome=v,
                    Failure=digest(r["failures"][k]) if v == "failed" else "",
                    Covered=hit,
                    Changed=False,
                    Relation=relation if k in checks else None,
                )
            )
        return dict(
            Snapshot=p["base"],
            TestTree=digest([suite, tests]),
            Target=digest(p),
            Events=events,
            Change=digest(code) if code else "",
        )

    def transcript(file):
        r = read(file)
        patchcode = patch(p, "edit", r)
        series = [None, None] + ([patchcode, patchcode, None] if patchcode else [])
        return dict(
            Arm=file.stem.split("-")[-1],
            Receipt=digest(r),
            Tokens=r["input"] + r["output"],
            Change=digest(patchcode) if patchcode else None,
            Runs=[replay(c) for c in series],
        )

    with cf.ThreadPoolExecutor(3) as pool:
        return list(pool.map(transcript, sorted(folder.glob(p["base"] + "-*.json"))))


if __name__ == "__main__":
    rows = [x for item in read(report / "composition.json") for x in transcripts(item)]
    pin(folder / "transcripts.json", rows, True)
