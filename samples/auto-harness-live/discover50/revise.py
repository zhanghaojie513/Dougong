"""Development-only verifier repair. Deliberately no import or read of blind scores."""

from trial import *


def diagnose(code, text):
    try:
        tree = ast.parse(text)
    except SyntaxError as e:
        return str(e)
    if any(isinstance(n, (ast.Import, ast.ImportFrom)) for n in ast.walk(tree)):
        return "Rejected import. Use preloaded globals."
    pairs = probe(text, None)
    if not pairs:
        return "No executable results. Check syntax, prohibited operations, argument and result serialization."
    seen = {}
    signature = ast.parse(code).body[0].args
    low = len(signature.args) - len(signature.defaults)
    for a, y in pairs:
        if not low <= len(a) <= len(signature.args):
            return dict(
                error="argument count mismatch; wrap list inputs inside the positional list",
                args=a,
            )
        k = encode(a)
        if k in seen and encode(y) != encode(seen[k]):
            return dict(error="contradiction on identical input", args=a)
        seen[k] = y
    return "Insufficient coverage or disagreement. Use distinct, valid positional argument lists with both passing controls and defect witnesses. Cross-check expected result type."


def improve(i, live):
    original = task(i, False)
    src = source(tasks[i], tasks[i]["base"])
    data = dict(issue=tasks[i]["issue"], source=src)
    checks = list(original["checks"])
    bills = []
    for j, key in enumerate(["discover", "challenge"]):
        if checks[j]:
            continue
        prior = (
            read(run / (original["bills"][key][-1]["id"] + ".json"))
            .get("text", "")
            .strip()
        )
        if prior.startswith("```"):
            prior = prior.partition("\n")[2][:-3].strip()
        for attempt in range(2):
            reason = diagnose(src, prior)
            prior, cost = dispatch(
                i,
                f"revise-{key}-{attempt}",
                generator
                + " Rewrite your rejected verifier based on the diagnostic. Keep checks meaningful. Use "
                + (
                    "a calculated oracle."
                    if j == 0
                    else "a different set of hand-calculated boundary examples."
                ),
                dict(data, failed=prior, reason=reason),
                live,
            )
            bills += cost
            checks[j] = evidence(src, prior)
            if checks[j]:
                break
    tests = joint(*checks)
    flags = {k: passes(v, tests) for k, v in original["patches"].items()}
    result = dict(checks=checks, calls=bills, flags=flags)
    pin(run / f"revised-{i}", result, live)
    return original, result


def reroute(live):
    pin(run / "seal", seal(), False)
    pin(
        run / "revision-seal",
        hashlib.sha256(Path(__file__).read_bytes()).hexdigest(),
        live,
    )
    history = []
    choices = []
    with concurrent.futures.ThreadPoolExecutor(3) as pool:
        for i, (original, result) in enumerate(
            pool.map(lambda i: improve(i, live), range(3))
        ):
            q = query(tasks[i])
            if (
                joint(*result["checks"])
                and not any(measure(bs)["unknown"] for bs in original["bills"].values())
                and not measure(result["calls"])["unknown"]
            ):
                for a in arms:
                    cost = measure(
                        original["bills"][a]
                        + (original["bills"]["discover"] if a == "guided" else [])
                    )
                    history.append(
                        dict(
                            Family=q["family"],
                            Features=q["features"],
                            Solver=a,
                            Passed=result["flags"][a],
                            Tokens=cost["known"],
                        )
                    )
            choices.append(choose(history))
            pin(run / f"new-g{i+1}", dict(history=history, routes=choices[-1]), live)
            print("revised", i, result["flags"], choices[-1], flush=True)

        def independent(i):
            route = choices[-1][i - 3]
            t = tasks[i]
            data = dict(source=source(t, t["base"]), issue=t["issue"])
            tests = []
            bills = []
            if route == "guided":
                g, bills = dispatch(
                    i,
                    "fresh-discover",
                    generator
                    + " Invent an algorithmic oracle and generate a family of tests in a loop.",
                    data,
                    live,
                )
                tests = evidence(data["source"], g)
            z, c = solve(i, data, route, live, "fresh-", tests)
            return dict(index=i, route=route, patch=z, bills=bills + c)

        out = list(pool.map(independent, range(3, len(tasks))))
        pin(run / "fresh", out, live)
        return out


if __name__ == "__main__":
    os.umask(0o077)
    with (run / "revision.lock").open("a") as f:
        fcntl.flock(f, fcntl.LOCK_EX | fcntl.LOCK_NB)
        reroute(sys.argv[1] == "run")
