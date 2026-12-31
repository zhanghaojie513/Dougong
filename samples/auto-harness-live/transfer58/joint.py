"""Permit backward-compatible keyword-only parameters only on changed cross-file edges."""

from screen import *
from delta import review, line_patch, line_payload
from study import ast, encode


def request_joint(t):
    p = line_payload(t)
    p["system"] = p["system"].replace(
        "Keep signatures, indentation and unrelated behavior.",
        "Keep indentation and unrelated behavior. You may append optional keyword-only parameters with scalar literal defaults only if another displayed file has an observed caller you edit to pass them by name. Preserve existing calls. Trace both sides of the interface and return a coherent fix. Use multiple files only when required by the issue.",
    )
    return p


def extension(old, new):
    (a,) = ast.parse(old).body
    (b,) = ast.parse(new).body
    check(isinstance(b, ast.FunctionDef) and not b.decorator_list, "declaration")
    n = len(a.args.kwonlyargs)
    added = b.args.kwonlyargs[n:]
    check(0 < len(added) <= 4 and all(x.annotation is None for x in added), "keywords")
    check(
        all(
            isinstance(x, ast.Constant)
            and type(x.value) in (int, str, type(None), bool, float)
            for x in b.args.kw_defaults[n:]
        ),
        "defaults",
    )
    b.args.kwonlyargs = b.args.kwonlyargs[:n]
    b.args.kw_defaults = b.args.kw_defaults[:n]
    check(
        ast.dump(a.args) == ast.dump(b.args) and review(old, ast.unparse(b)),
        "signature or body",
    )
    return {arg.arg for arg in added}


def keywords(text, name):
    return {
        k.arg
        for call in ast.walk(ast.parse(text))
        if isinstance(call, ast.Call)
        and getattr(call.func, "id", getattr(call.func, "attr", None)) == name
        for k in call.keywords
    }


def joint_patch(t, r):
    p = read(job(t) / "surface")
    slots = p["slots"]
    modified = {}
    required = {}

    def validate(old, new):
        matches = [s["key"] for s in slots if s["text"] == old]
        if len(matches) != 1:
            return False
        key = matches[0]
        modified[key] = (old, new)
        if not review(old, new):
            required[key] = extension(old, new)
        return True

    try:
        changes = line_patch(t, r, validate)
        if not changes:
            return None
        for method, params in required.items():
            name = method.split(":")[1].split(".")[-1]
            if not any(
                b == method
                and cross((a, b))
                and a in modified
                and params
                <= keywords(modified[a][1], name) - keywords(modified[a][0], name)
                for a, b in p["links"]
            ):
                return None
        return changes
    except (AttributeError, TypeError, ValueError, SyntaxError, RecursionError):
        return None
