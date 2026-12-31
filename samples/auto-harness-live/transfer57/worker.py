"""Runs in a disposable snapshot with pytest discovery from the repository root."""

import os, sys, json, resource, math

resource.setrlimit(resource.RLIMIT_CPU, (18, 20))
cwd = os.getcwd() + "/"
sys.path[:0] = [cwd, cwd + "src", cwd + "lib", sys.argv[1]]
if application_deps := os.environ.get("TRACE_APPLICATION_DEPS"):
    sys.path.insert(3, application_deps)
import pytest
from functools import lru_cache

results = {}
edges = {}
calls = {}
values = {}
errors = {}
origins = {}
inputs = {}
sites = {}
failure_sites = {}
direct = set()
track_sites = bool(os.environ.get("TRACE_PLAIN"))


@lru_cache(maxsize=30000)
def identity(code):
    if not code.co_filename.startswith(cwd) or not code.co_filename.endswith(".py"):
        return None
    path = code.co_filename[len(cwd) :]
    if "test" in path or "<" in code.co_qualname:
        return None
    return path + ":" + code.co_qualname


def atom(v):
    if v is None and os.environ.get("TRACE_APPLICATION_ENTRY"):
        return "None"
    if (
        type(v) not in (str, int, bool, float, bytes)
        or (type(v) in (bytes, str) and len(v) > 128)
        or (type(v) == float and not math.isfinite(v))
    ):
        return None
    if type(v) == int and v.bit_length() > 128:
        return None
    return repr(v)


def trace(frame, event, value):
    if event not in ("call", "return"):
        return
    co = frame.f_code
    name = identity(co)
    if not name:
        return
    if event == "return":
        x = inputs.pop(id(frame), None)
        if x is not None and (v := atom(value)) is not None and len(values) < 8000:
            values.add((name, x, v))
        return
    if len(calls) < 600:
        calls.add(name)
    caller = frame.f_back
    if caller:
        if (
            track_sites
            and len(direct) < 2000
            and caller.f_code.co_filename.startswith(cwd)
        ):
            relative = caller.f_code.co_filename[len(cwd) :]
            if "test" in relative:
                direct.add((relative, caller.f_lineno, name))
        parent = identity(caller.f_code)
        if parent and name != parent and len(edges) < 1600:
            edges.add((parent, name))
    if (
        co.co_argcount == 1
        and not co.co_kwonlyargcount
        and not co.co_flags & 12
        and len(values) < 8000
    ):
        x = atom(frame.f_locals.get(co.co_varnames[0]))
        if x is not None:
            inputs[id(frame)] = x


def pytest_runtest_call(item):
    global calls, edges, values
    calls = set()
    edges = set()
    values = set()
    inputs.clear()
    direct.clear()
    sys.setprofile(trace)


def pytest_runtest_makereport(item, call):
    if call.when != "call":
        return
    sys.setprofile(None)
    origins[item.nodeid] = [sorted(calls), sorted(edges), sorted(values)]
    if track_sites:
        sites[item.nodeid] = sorted(direct)
        if call.excinfo:
            last = call.excinfo.traceback[-1]
            path = str(last.path)
            if path.startswith(cwd):
                failure_sites[item.nodeid] = [path[len(cwd) :], last.lineno + 1]
    if call.excinfo:
        errors[item.nodeid] = call.excinfo.typename


def pytest_runtest_logreport(report):
    if report.when == "call" or report.failed or report.skipped:
        results[report.nodeid] = report.outcome


flags = ["--runxfail"] if os.environ.get("TRACE_TEST_ORIGINS") else []
if os.environ.get("TRACE_PARTIAL"):
    flags.append("--continue-on-collection-errors")
if os.environ.get("TRACE_PLAIN"):
    flags.append("--assert=plain")
rc = pytest.main(
    [
        "-q",
        "-s",
        "--disable-warnings",
        "--tb=no",
        "-p",
        "no:logging",
        "-p",
        "no:cacheprovider",
        "-c",
        "trace51.ini",
        "--rootdir=.",
        *flags,
        ".",
    ],
    plugins=[sys.modules[__name__]],
)
if entry := os.environ.get("TRACE_APPLICATION_ENTRY"):
    import importlib
    import runpy

    sys.argv = [entry, "--help"]
    module, _, function = entry.partition(":")
    try:
        spec = importlib.util.find_spec(module if function else module + ".__main__")
        if spec is None or not spec.origin or not os.path.realpath(spec.origin).startswith(cwd):
            raise ImportError("application entry outside parent snapshot")
        if function:
            command = importlib.import_module(module)
            for name in function.split("."):
                command = getattr(command, name)
            app_status = command()
        else:
            runpy.run_module(module, run_name="__main__", alter_sys=True)
            app_status = 0
    except SystemExit as e:
        app_status = e.code
    except Exception as e:
        app_status = type(e).__name__
    app = {"application": app_status in (0, None)}
else:
    app = {}
print(
    "RESULT51"
    + json.dumps(
        dict(
            rc=int(rc),
            tests=results,
            trace=origins,
            errors=errors,
            **app,
            **(dict(sites=sites, failure_sites=failure_sites) if track_sites else {}),
        )
    )
)
