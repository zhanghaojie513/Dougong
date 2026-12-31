"""Re-synthesize on shared inputs. Prior conflicting predictions are not used as labels."""

from consensus import *


def rebuild(i, live):
    t = tasks[i]
    src = source(t, t["base"])
    common = dict(source=src, issue=t["issue"])
    prior = read(run / f"revised-{i}")["checks"]
    rejected = read(run / f"cross-{i}")
    check(not rejected["tests"], "already confirmed")
    xs = [x for batch in prior for x, y in batch]
    old = probe(src, xs)
    errors = [x for x, y in zip(xs, old or []) if y[0] == "error"]
    diag = dict(
        previousInputs=xs,
        exceptions=errors,
        problem="Cross-checks did not confirm two changes and one control. Check argument nesting and exact return types.",
    )
    code, cost = dispatch(
        i,
        "rebuild",
        generator
        + " Use a loop. A single positional parameter that takes a list requires args=[that_list], never args=that_list. Include at least four bug triggers and four ordinary calls.",
        dict(common, audit=diag),
        live,
    )
    checks = evidence(src, code)
    refs = []
    for j, objective in enumerate(
        [
            "Use a direct specification implementation, not a minimal patch.",
            "Design an alternative algorithm using the function documentation and existing behavior.",
        ]
    ):
        text, more = dispatch(
            i,
            "recheck" + str(j),
            "Return raw Python only. Define a single pure reference function preserving the exact original name and signature to calculate expected results under the issue. Preserve unrelated behavior including return types. No examples. "
            + objective,
            dict(common, unlabelled=[x for x, _ in checks]),
            live,
        )
        cost += more
        refs.append(candidate(src, text))
    tests = witnesses(src, [checks], refs)
    r = read(run / f"result-{i}")
    result = dict(
        index=i,
        checks=checks,
        tests=tests,
        bills=cost,
        flags={a: passes(z, tests) for a, z in r["patches"].items()},
    )
    pin(run / f"rebuilt-{i}", result, live)
    return result


def learn(live):
    pin(run / "seal", seal(), False)
    pin(
        run / "last-seal",
        dict(
            files=[
                hashlib.sha256((home / p).read_bytes()).hexdigest()
                for p in ("reconcile.py", "consensus.py", "revise.py")
            ],
            parents=[digest(read(run / f"cross-{i}")) for i in range(3)],
        ),
        live,
    )
    history = []
    with concurrent.futures.ThreadPoolExecutor(3) as pool:
        for i, r in enumerate(pool.map(lambda i: rebuild(i, live), range(3))):
            q = query(tasks[i])
            costs = read(run / f"result-{i}")["bills"]
            if (
                r["tests"]
                and not measure(
                    r["bills"]
                    + read(run / f"revised-{i}")["calls"]
                    + read(run / f"cross-{i}")["bills"]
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
            pin(run / f"final-g{i+1}", dict(history=history, routes=routes), live)
            print("generation", i + 1, len(r["tests"]), r["flags"], routes, flush=True)

        def apply(i):
            a = routes[i - 3]
            if a == read(run / "cross-held")[i - 3]["route"]:
                return read(run / "cross-held")[i - 3]
            t = tasks[i]
            data = dict(issue=t["issue"], source=source(t, t["base"]))
            tests = []
            bills = []
            if a == "guided":
                g, bills = dispatch(
                    i,
                    "last-discover",
                    generator
                    + " Invent an algorithmic oracle and generate a family of tests in a loop.",
                    data,
                    live,
                )
                tests = evidence(data["source"], g)
            z, cost = solve(i, data, a, live, "last-", tests)
            return dict(index=i, route=a, patch=z, bills=bills + cost)

        pin(run / "final-held", list(pool.map(apply, range(3, len(tasks)))), live)


if __name__ == "__main__":
    os.umask(0o077)
    with (run / "last.lock").open("a") as f:
        fcntl.flock(f, fcntl.LOCK_EX | fcntl.LOCK_NB)
        learn(sys.argv[1] == "run")
