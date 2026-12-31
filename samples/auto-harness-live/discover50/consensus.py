"""Test provisional contracts against independently prompted computations on common inputs."""

from trial import *


def witnesses(src, checks, refs):
    fn = ast.parse(src).body[0]
    if fn.args.vararg or fn.args.kwarg or fn.args.kwonlyargs:
        return []
    upper = len(fn.args.args) + len(fn.args.posonlyargs)
    lower = upper - len(fn.args.defaults)
    pool = {}
    for batch in checks:
        for x, y in batch:
            if lower <= len(x) <= upper:
                pool.setdefault(encode(x), {})[encode(y)] = (x, y)
    pairs = [
        next(iter(values.values())) for values in pool.values() if len(values) == 1
    ]
    if len(pairs) < 4 or len(refs) != 2 or not all(refs):
        return []
    xs = [x for x, y in pairs]
    a, b, old = [probe(f, xs) for f in refs + [src]]
    if not a or not b or not old:
        return []
    agreed = []
    changes = []
    for (x, y), left, right, prior in zip(pairs, a, b, old, strict=True):
        if encode(y) == encode(left) == encode(right):
            agreed.append([x, y])
            changes.append(encode(prior) != encode(y))
    if (
        len(agreed) < 4
        or sum(changes) < 2
        or all(changes)
        or len({encode(y) for _, y in agreed}) < 2
    ):
        return []
    return agreed if all(passes(f, agreed) for f in refs) else []


def cross(i, live):
    original = read(run / f"result-{i}")
    revised = read(run / f"revised-{i}")
    t = tasks[i]
    src = source(t, t["base"])
    fn = ast.parse(src).body[0]
    interface = dict(
        name=fn.name,
        signature=ast.unparse(fn.args),
        doc=ast.get_docstring(fn),
        issue=t["issue"],
    )
    refs = []
    bills = []
    for n, data in enumerate([interface, dict(interface, buggy=src)]):
        method = [
            "from the API and requirements only",
            "with a structurally different computation from the buggy source",
        ][n]
        text, cost = dispatch(
            i,
            "oracle" + str(n),
            "Design a pure executable test oracle "
            + method
            + ". Return just one Python function with the exact supplied name and signature computing the intended return value on arbitrary valid calls, preserving exact output types. No test data or examples.",
            data,
            live,
        )
        refs.append(candidate(src, text))
        bills += cost
    tests = witnesses(src, revised["checks"], refs)
    flags = {a: passes(z, tests) for a, z in original["patches"].items()}
    result = dict(
        index=i, tests=tests, bills=bills, flags=flags, refs=[digest(z) for z in refs]
    )
    pin(run / f"cross-{i}", result, live)
    return result


def review(live):
    pin(run / "seal", seal(), False)
    pin(
        run / "cross-seal",
        dict(
            code=hashlib.sha256(Path(__file__).read_bytes()).hexdigest(),
            parents=[digest(read(run / f"revised-{i}")) for i in range(3)],
        ),
        live,
    )
    history = []
    with concurrent.futures.ThreadPoolExecutor(3) as pool:
        for i, r in enumerate(pool.map(lambda i: cross(i, live), range(3))):
            original = read(run / f"result-{i}")
            q = query(tasks[i])
            costs = original["bills"]
            if (
                r["tests"]
                and not measure(
                    r["bills"]
                    + read(run / f"revised-{i}")["calls"]
                    + sum(costs.values(), [])
                )["unknown"]
            ):
                for a in arms:
                    tokens = measure(
                        costs[a] + (costs["discover"] if a == "guided" else [])
                    )["known"]
                    history.append(
                        dict(
                            Family=q["family"],
                            Features=q["features"],
                            Solver=a,
                            Passed=r["flags"][a],
                            Tokens=tokens,
                        )
                    )
            routes = choose(history)
            pin(run / f"cross-g{i+1}", dict(history=history, routes=routes), live)
            print("generation", i + 1, len(r["tests"]), r["flags"], routes, flush=True)

        def apply(i):
            t = tasks[i]
            a = routes[i - 3]
            data = dict(issue=t["issue"], source=source(t, t["base"]))
            tests = []
            bills = []
            if a == "guided":
                g, bills = dispatch(
                    i,
                    "cross-discover",
                    generator
                    + " Invent an algorithmic oracle and generate a family of tests in a loop.",
                    data,
                    live,
                )
                tests = evidence(data["source"], g)
            z, cost = solve(i, data, a, live, "cross-", tests)
            return dict(index=i, route=a, patch=z, bills=bills + cost)

        pin(run / "cross-held", list(pool.map(apply, range(3, len(tasks)))), live)


if __name__ == "__main__":
    os.umask(0o077)
    with (run / "cross.lock").open("a") as f:
        fcntl.flock(f, fcntl.LOCK_EX | fcntl.LOCK_NB)
        review(sys.argv[1] == "run")
