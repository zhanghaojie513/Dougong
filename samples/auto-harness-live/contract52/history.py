"""Learn where contracts have historically changed, using exclusively ancestral test files."""

from common import *
import re, math, collections


def words(s):
    return set(re.findall(r"[^\W_]+", re.sub("([a-z])([A-Z])", r"\1 \2", s).casefold()))


def methods(raw):
    try:
        tree = ast.parse(raw)
    except (ValueError, SyntaxError):
        return {}
    result = {}
    for parent in [tree] + [n for n in ast.walk(tree) if isinstance(n, ast.ClassDef)]:
        for n in parent.body:
            if isinstance(
                n, (ast.FunctionDef, ast.AsyncFunctionDef)
            ) and n.name.startswith("test"):
                name = (parent.name + "::" if parent is not tree else "") + n.name
                result[name] = ast.unparse(n)
    return result


def features(title, tests):
    q = words(title)
    terms = {n: words(v) for n, v in tests.items()}
    df = collections.Counter(w for s in terms.values() for w in s)

    def vector(n):
        names = words(n)
        s = terms[n]
        common = q & s
        return [
            len(q & names),
            len(common),
            len(common) / max(1, len(q | s)),
            sum(math.log((1 + len(tests)) / (1 + df[w])) for w in sorted(common)),
            len(s),
        ]

    return {k: vector(k) for k in tests}


def history(t):
    samples = []
    for path in t["suite"]:
        log = git(
            t, "log", "-30", "--no-merges", "--format=%H %P %s", t["base"], "--", path
        ).decode(errors="replace")
        for entry in log.splitlines():
            parts = entry.split(" ", 2)
            if len(parts) != 3 or not parts[1]:
                continue
            h, parent, title = parts
            try:
                a, b = [
                    methods(git(t, "show", rev + ":" + path)) for rev in (parent, h)
                ]
            except subprocess.CalledProcessError:
                continue
            changed = {n for n in a if n in b and a[n] != b[n]}
            same = {n for n in a if a[n] == b.get(n)}
            if changed and same:
                v = features(title, a)
                samples.extend([h, v[n], n in changed] for n in sorted(changed | same))
    return samples


def learn(rows):
    # One learned split. Optimize F1 on prior edits, no fixed language or business thresholds.
    if not rows:
        return None
    positives = sum(y for _, x, y in rows)
    best = 2 * positives / (len(rows) + positives)
    rule = None
    for j in range(len(rows[0][1])):
        groups = collections.defaultdict(list)
        for _, x, y in rows:
            groups[x[j]].append(y)
        tp = seen = 0
        for cutoff in sorted(groups, reverse=True):
            seen += len(groups[cutoff])
            tp += sum(groups[cutoff])
            f = 2 * tp / (seen + positives)
            if f > best:
                best = f
                rule = [j, cutoff]
    return rule


def detect(t, base, rule):
    scores = {}
    for path in t["suite"]:
        tests = methods(git(t, "show", t["base"] + ":" + path))
        for n, x in features(t["title"], tests).items():
            scores[path + "::" + n] = None if rule is None else x[rule[0]] >= rule[1]
    return {
        k: scores.get(k.split("[", 1)[0])
        for k in base["calls"]
        if base["tests"].get(k) == "passed"
    }


if __name__ == "__main__":
    for t in read(here / "tasks.json") + read(here / "holdout.json"):
        p = root / (t["base"][:12] + ".history")
        samples = read(p) if p.exists() else history(t)
        pin(p, samples, True)
        print(t["repo"], len(samples), learn(samples), flush=True)
