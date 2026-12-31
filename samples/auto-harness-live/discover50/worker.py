"""One disposable sandbox per function. Generator never receives a candidate."""

import ast, contextlib, decimal, io, json, math, re, resource, signal, string, sys, urllib.parse
from decimal import Decimal
from types import SimpleNamespace
import __future__

resource.setrlimit(resource.RLIMIT_CPU, (2, 3))
signal.alarm(3)


def decode(x):
    if set(x) == {"$decimal"}:
        return Decimal(x["$decimal"])
    if set(x) == {"$tag"}:
        return SimpleNamespace(name=x["$tag"])
    return x


def encode(x):
    if isinstance(x, Decimal):
        return {"$decimal": str(x)}
    if isinstance(x, SimpleNamespace):
        return {"$tag": x.name}
    raise TypeError


def observed(x):
    if isinstance(x, (list, tuple)):
        return [type(x).__name__, [observed(i) for i in x]]
    if isinstance(x, dict):
        return [
            "dict",
            sorted([[observed(k), observed(v)] for k, v in x.items()], key=repr),
        ]
    return [type(x).__name__, x]


def run(code, args):
    node = ast.parse(code)
    (f,) = node.body
    assert isinstance(f, ast.FunctionDef) and not f.decorator_list
    forbidden = (
        "open",
        "input",
        "eval",
        "exec",
        "globals",
        "locals",
        "vars",
        "breakpoint",
        "getattr",
        "setattr",
        "delattr",
        "compile",
        "help",
        "exit",
        "quit",
        "sys",
        "signal",
        "resource",
        "type",
        "memoryview",
    )
    for v in ast.walk(node):
        assert not isinstance(
            v, (ast.Import, ast.ImportFrom, ast.Global, ast.Nonlocal, ast.ClassDef)
        )
        if isinstance(v, ast.Attribute):
            assert not v.attr.startswith("_")
        if isinstance(v, ast.Name):
            assert not v.id.startswith("__") and v.id not in forbidden
    env = {
        k: globals()[k]
        for k in (
            "decimal",
            "Decimal",
            "string",
            "math",
            "re",
            "urllib",
            "SimpleNamespace",
        )
    }
    env["SwiftError"] = ValueError
    exec(
        compile(node, "fragment", "exec", flags=__future__.annotations.compiler_flag),
        env,
    )
    func = env[f.name]
    if args is None:
        result = []
        for a, y in func():
            assert isinstance(a, (tuple, list)) and len(result) < 48
            result.append([list(a), observed(y)])
        return result
    result = []
    for a in args:
        try:
            y = observed(func(*a))
        except (NameError, MemoryError, ImportError):
            raise
        except Exception as e:
            y = ["error", type(e).__name__]
        result.append(y)
    return result


with contextlib.redirect_stdout(io.StringIO()):
    out = json.dumps(
        run(**json.load(sys.stdin, object_hook=decode)), default=encode, allow_nan=False
    )
    assert len(out) < 65536
print(out)
