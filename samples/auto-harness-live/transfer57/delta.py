"""Second-pass audit of immutable responses. Isolated execution remains mandatory."""

from lines import *


def review(original, text):
    accepted = candidate(original, text)
    if accepted:
        return accepted
    if not isinstance(text, str) or len(text) > 12000:
        return None
    try:
        (old,) = ast.parse(original).body
        (new,) = ast.parse(text).body
        if (
            not isinstance(new, ast.FunctionDef)
            or new.name != old.name
            or new.decorator_list
        ):
            return None
        if ast.dump(old.args) != ast.dump(new.args):
            return None
        count = 0
        for a, b in zip(old.body, new.body):
            if ast.dump(a, include_attributes=True) != ast.dump(
                b, include_attributes=True
            ):
                break
            count += 1
        if not count or count == len(new.body):
            return None
        end = old.body[count - 1].end_lineno
        if (
            original.splitlines(keepends=True)[:end]
            != text.splitlines(keepends=True)[:end]
        ):
            return None
        # Retain the signature and the entire changed suffix, including all nested code.
        # The original prefix runs before any replacement. Never admit changed imports,
        # reflection or new bindings of names read by that prefix.
        prefix = {
            x.id
            for stmt in old.body[:count]
            for x in ast.walk(stmt)
            if isinstance(x, ast.Name) and isinstance(x.ctx, ast.Load)
        }

        def bindings(body):
            return {
                x.id
                for stmt in body
                for x in ast.walk(stmt)
                if isinstance(x, ast.Name) and isinstance(x.ctx, (ast.Store, ast.Del))
            }

        if (bindings(new.body[count:]) ^ bindings(old.body[count:])) & prefix:
            return None
        old.body = old.body[count:] or [ast.Pass()]
        new.body = new.body[count:]
        if candidate(ast.unparse(old), ast.unparse(new)):
            return text
    except (ValueError, SyntaxError, TypeError, RecursionError, AttributeError):
        pass


def corrected(t, mode, response):
    return (
        line_patch(t, response, review)
        if mode == "lines"
        else try_patch(t, surface(t, mode), response, review)
    )


if __name__ == "__main__":
    t = next(t for t in read(folder / "tasks.json") if t["base"] == sys.argv[-1])
    d = job(t)
    r = read(d / "sdk.answer")
    check(
        digest(r) == read(d / "sdk.row")["response"]
        and digest(line_payload(t)) == read(d / "sdk.intent")["request"],
        "receipt",
    )
    change = corrected(t, "lines", r)
    if change:
        delta, methods = change
        pin(d / "methods", methods, True)
        ordinary = read(d / "before")
        selected = {s["key"] for s in surface(t, "graph")}
        a, b = stable_run(t, delta)
        restored = run(t, origins=True)
        pin(
            d / "patched",
            [observe(t, x, ordinary, selected) for x in [a, b, restored]],
            True,
        )
    print(json.dumps(dict(read(d / "sdk.row"), files=len(change[0]) if change else 0)))
