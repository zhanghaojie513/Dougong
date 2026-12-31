"""Prequential comparison. Count repeat observations separately, weight repositories equally."""

from contracts import *


def fit(groups, macro):
    groups = [rows for rows in groups if rows]
    if not groups:
        return None
    positives = [sum(y for _, y in rows) for rows in groups]
    if not sum(positives):
        return None

    def value(tp, seen):
        if macro:
            return sum(
                2 * a / max(1, b + c) for a, b, c in zip(tp, seen, positives)
            ) / len(groups)
        return 2 * sum(tp) / (sum(positives) + sum(seen))

    best = value(positives, list(map(len, groups)))
    model = None
    for j in range(len(groups[0][0][0])):
        events = collections.defaultdict(collections.Counter)
        for i, rows in enumerate(groups):
            for x, y in rows:
                events[x[j]][i, y] += 1
        tp = [0] * len(groups)
        seen = tp.copy()
        for cut in sorted(events, reverse=True):
            for (i, y), count in events[cut].items():
                seen[i] += count
                if y:
                    tp[i] += count
            score = value(tp, seen)
            if score > best:
                best = score
                model = [j, cut]
    return model


def predict(model, x):
    return model is not None and x[model[0]] >= model[1]


def evaluate(model, rows):
    tp = fp = fn = tn = 0
    for x, y in rows:
        if predict(model, x):
            if y:
                tp += 1
            else:
                fp += 1
        elif y:
            fn += 1
        else:
            tn += 1
    return dict(model=model, tp=tp, fp=fp, fn=fn, tn=tn)


def forecast():
    groups = []
    scores = []
    tasks = read(here / "tasks.json")
    for p, t in corpus():
        data = read(root / (p.name + ".labels"))
        rows = [row for _, _, items in data for row in items]
        if len(groups) >= 12:
            task = tasks[len(groups) - 12]
            check(task["repo"] == t["repo"], "order")
            models = dict(
                frozen=fit(groups[:12], False),
                pooled=fit(groups, False),
                balanced=fit(groups, True),
            )
            summary = {k: evaluate(m, rows) for k, m in models.items()}
            scores.append(dict(repo=t["repo"], history=digest(data), **summary))
            predictions = {}
            for path in task["suite"]:
                old = assertions(git(t, "show", t["base"] + ":" + path))
                for k, x in vector(task["title"], old).items():
                    predictions[digest([path, k])] = [
                        old[k],
                        predict(models["balanced"], x),
                    ]
            pin(root / (p.name + ".forecast"), predictions, True)
        groups.append(rows)
    pin(root / "forecast", scores, True)
    for key in ["frozen", "pooled", "balanced"]:
        print(
            key, {k: sum(r[key][k] for r in scores) for k in ["tp", "fp", "fn", "tn"]}
        )


if __name__ == "__main__":
    forecast()
