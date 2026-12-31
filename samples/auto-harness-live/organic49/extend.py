"""Same-family extension after study 49. Never train on holdout outcomes."""

from trial import *
from finite import unique_verified
from itertools import permutations


def search(r):
    x, y = r["source"], r["before"]
    if len(tokens(x)) != len(tokens(y)):
        return None

    def render_order(seq):
        it = iter(seq)
        return field.sub(lambda _: next(it), y)

    return unique_verified(
        (render_order(p) for p in permutations(tokens(x))), lambda z: accepts(r, z), 720
    )


def rest():
    seen = {r["source"] for r in read(root / "tasks.json")}
    for p in sorted((root / "candidates").glob("nextcloud--*")):
        for r in read(p):
            a, b = tokens(r["source"]), tokens(r["before"])
            if (
                len(a) != len(b)
                or r["source"] in seen
                or any(t[1:-1].strip() != t[1:-1] for t in b)
            ):
                continue
            inspect(r)
            seen.add(r["source"])
            yield r


def extend(live):
    if live:
        pin(run / "extra-tasks", list(rest()), True)
    rows = read(run / "extra-tasks")
    orig = read(output / "report.json")
    for p in [
        home / f for f in ("trial.py", "verify.py", "catalog.py", "mine.py", "cloud.py")
    ] + [
        dll,
        dll.with_name("Dougong.Evolution.dll"),
        home.parent / "verified46/live.py",
        root / "tasks.json",
    ]:
        check(sha(p.read_bytes()) == orig["seal"][p.name], "drift")
    seal = {
        p.name: sha(p.read_bytes())
        for p in (
            home / "extend.py",
            home / "finite.py",
            run / "extra-tasks",
            run / "g3",
            output / "report.json",
        )
    }
    pin(run / "extra-seal", seal, live)

    def measure(fn):
        start = time.monotonic()
        result = fn()
        return result, time.monotonic() - start

    def local():
        guesses = predict(read(run / "g3"), rows)
        return [materialize(r, z) for r, z in zip(rows, guesses, strict=True)]

    hits, lt = measure(local)
    scanned, st = measure(lambda: [materialize(r, search(r)) for r in rows])
    routed, rt = measure(
        lambda: [hit or materialize(r, search(r)) for r, hit in zip(rows, hits)]
    )
    calls = []
    results = []
    with concurrent.futures.ThreadPoolExecutor(3) as pool:
        for i, (z, call) in enumerate(
            pool.map(ask, [("extra", i, r, live) for i, r in enumerate(rows)])
        ):
            calls.append(call)
            if call.get("error") == "URLError":
                z, call = ask(("extra-retry", i, rows[i], live))
                calls.append(call)
            r = rows[i]
            results.append(
                dict(
                    repo=r["repo"],
                    commit=r["commit"],
                    path=r["path"],
                    blob=r["blob"],
                    sourceHash=sha(enc(r["source"])),
                    beforeHash=sha(enc(r["before"])),
                    direct=materialize(r, z),
                    local=hits[i],
                    search=scanned[i],
                    routed=routed[i],
                )
            )
    pin(output / "extension.json", dict(seal=seal, results=results, calls=calls), live)
    print("local, search, additional routing (s)", lt, st, rt)


if __name__ == "__main__":
    os.umask(0o077)
    with (run / "lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        extend(sys.argv[1] == "run")
