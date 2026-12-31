"""Extract executable scalar equalities from existing pytest assertions."""

from collections import defaultdict
from functools import lru_cache

from select59 import study


@lru_cache(maxsize=128)
def assertions(repo, base, path):
    tree = study.ast.parse(study.git(dict(repo=repo, base=base), "show", base + ":" + path))
    result = {}
    owners = {}
    for fn in study.ast.walk(tree):
        if not isinstance(fn, study.ast.FunctionDef):
            continue
        for node in study.ast.walk(fn):
            if isinstance(node, study.ast.Assert):
                owners[node] = fn
    for node, fn in owners.items():
        if not isinstance(node, study.ast.Assert) or not isinstance(node.test, study.ast.Compare):
            continue
        left = node.test.left
        if len(node.test.ops) != 1 or not isinstance(node.test.ops[0], study.ast.Eq):
            continue
        right = node.test.comparators[0]
        if not all(isinstance(call, study.ast.Call) and isinstance(call.func, study.ast.Name)
                   and len(call.args) == 1 and not call.keywords for call in (left, right)):
            continue
        if not isinstance(left.args[0], (study.ast.Name, study.ast.Constant)) or (
            study.ast.dump(left.args[0]) != study.ast.dump(right.args[0])
        ):
            continue
        origins = {}
        for d in fn.decorator_list:
            if not isinstance(d, study.ast.Call) or study.ast.unparse(d.func) != "pytest.mark.parametrize":
                continue
            if len(d.args) != 2 or not isinstance(d.args[0], study.ast.Constant) or (
                not isinstance(left.args[0], study.ast.Name) or d.args[0].value != left.args[0].id
            ) or not isinstance(d.args[1], (study.ast.List, study.ast.Tuple)):
                continue
            for example in d.args[1].elts:
                if isinstance(example, study.ast.Constant):
                    origins[repr(example.value)] = study.digest([path, example.lineno, example.col_offset])
        result[node.lineno] = (left.func.id, right.func.id, origins)
    return result


def dependency_path(edges, root):
    seen = set()
    stack = [root]
    while stack:
        method = stack.pop()
        if method in seen:
            continue
        seen.add(method)
        stack.extend(edges[method])
    return sorted(seen)


def observations(task, run):
    """Use exact captured inputs, with conservative dependency closure across each test."""
    by_site = defaultdict(list)
    for test, sites in run["sites"].items():
        if run["tests"].get(test) not in ("passed", "failed"):
            continue
        calls, links, values = run["trace"][test]
        if len(calls) >= 600 or len(links) >= 1600 or len(values) >= 8000 or len(sites) >= 2000:
            continue
        edges = defaultdict(set)
        observed = defaultdict(set)
        for caller, method in links:
            edges[caller].add(method)
        for method, argument, value in values:
            observed[method].add((argument, value))
        direct = defaultdict(set)
        for path, line, method in sites:
            direct[path, line].add(method)
        for (path, line), methods in direct.items():
            if not study.re.fullmatch(r"[\w./-]+\.py", path) or ".." in path:
                continue
            assertion = assertions(task["repo"], task["base"], path).get(line)
            if not assertion or len(methods) != 2 or assertion[0] == assertion[1]:
                continue
            *names, origins = assertion
            left, right = [next((m for m in methods if m.split(":")[1] == name), None)
                           for name in names]
            if not left or not right or any(len(observed[m]) != 1 for m in (left, right)):
                continue
            (left_arg, left_value), = observed[left]
            (right_arg, right_value), = observed[right]
            if left_arg != right_arg:
                continue
            by_site[path, line, left, right].append(dict(
                test=test, argument=left_arg, left=left_value, right=right_value,
                origin=origins.get(left_arg, study.digest([path, line])),
                left_path=dependency_path(edges, left), right_path=dependency_path(edges, right),
                exact_failure=(run["errors"].get(test) == "AssertionError"
                               and run["failure_sites"].get(test) == [path, line]),
                passed=run["tests"][test] == "passed",
            ))
    return by_site


def discover(task, run, selected, primary):
    """Freeze operand roles using the original edit scope, without later files or labels."""
    plans = []
    claimed = set()
    for site, rows in sorted(observations(task, run).items()):
        _, _, left, right = site
        if primary in (left, right):
            forward = left == primary
        elif (left in selected) != (right in selected):
            forward = left in selected
        else:
            continue
        passes = sorted(r["test"] for r in rows if r["passed"] and r["left"] == r["right"])
        failures = {r["test"] for r in rows if r["exact_failure"] and r["left"] != r["right"]}
        if len(passes) < 2 or not failures or claimed.intersection(failures):
            continue
        cases = [r for r in rows if r["test"] in failures or r["test"] in passes]
        if len({r["argument"] for r in cases}) != len(cases):
            continue
        plans.append(dict(site=site, forward=forward, seed=passes[0], failures=sorted(failures),
                          cases=sorted(r["test"] for r in cases)))
        claimed.update(failures)
    return plans


def project(task, run, plans):
    """Preserve the test, input and assertion identity on all candidate and omission replays."""
    sites = observations(task, run)
    for plan in plans:
        site = tuple(plan["site"])
        _, _, left, right = site
        subject, reference = ("left", "right") if plan["forward"] else ("right", "left")
        by_test = {r["test"]: r for r in sites.get(site, [])}
        for test in plan["cases"]:
            row = by_test.get(test)
            if not row:
                continue
            relation = study.digest(site)
            sample = test if test in plan["failures"] else relation + ":" + test
            expected_value = row[reference]
            actual_value = row[subject]
            # A different failure elsewhere must not be presented as the original mismatch.
            if actual_value != expected_value and not row["exact_failure"]:
                continue
            if actual_value == expected_value and not row["passed"]:
                continue
            yield relation, dict(
                Test=sample, SeedTest=plan["seed"], Input=study.digest(row["argument"]),
                Origin=row["origin"],
                Subject=left if plan["forward"] else right,
                Reference=right if plan["forward"] else left,
                Actual=study.digest(actual_value), Expected=study.digest(expected_value),
                SubjectPath=row[subject + "_path"], ReferencePath=row[reference + "_path"],
            )
