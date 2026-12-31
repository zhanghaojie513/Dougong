from dispatch import *

dll = home.parent / "bin/Release/net11.0/auto-harness-live.dll"


def sdk(**data):
    return json.loads(
        subprocess.check_output(
            ["dotnet", dll, "repository-behavior"], input=encode(data)
        )
    )


def obs(r):
    return [
        dict(Test=n, Outcome=v, Covered=n in r["calls"]) for n, v in r["tests"].items()
    ]


def evaluate(t, arm, mode, context=None):
    stem = t["base"][:10]
    p = study / (stem + "-" + arm + ".eval")
    if p.exists():
        return read(p)
    base = study / (stem + ".base")
    if not base.exists():
        a, b = run(t), run(t)
        pin(base, [a, b], True)
    a, b = read(base)
    r = dispatch(t, arm, mode, context)
    bills = [read(f) for f in sorted(study.glob(stem + "-" + arm + "-*.json"))]
    verdict = dict(Preserved=False, Recovered=[])
    change = patch(t, mode, r)
    if change:
        try:
            pair = [run(t, change), run(t, change)]
            verdict = sdk(runs=list(map(obs, [a, b, *pair])))
            pin(study / (stem + "-" + arm + ".test"), pair, True)
        except (ValueError, subprocess.SubprocessError) as e:
            print("invalid execution", e)
    result = dict(
        arm=arm,
        mode=mode,
        patch=digest(change),
        tokens=sum(x.get("input", 0) + x.get("output", 0) for x in bills),
        unknown=sum("output" not in x for x in bills),
        **verdict
    )
    pin(p, result, True)
    print(t["repo"], result, flush=True)
    return result


if __name__ == "__main__":
    for key in sys.argv[1:]:
        t = read(Path(key + ".task"))
        for mode in ["whole", "edit"]:
            evaluate(t, mode, mode)
