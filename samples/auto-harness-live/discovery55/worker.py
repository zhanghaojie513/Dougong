"""Only inside the trace51 disposable sandbox. Keep dynamic call origins, never file contents."""

import json, sys, os, resource

resource.setrlimit(resource.RLIMIT_CPU, (12, 15))
cwd = os.getcwd()
sys.path[:0] = [cwd, cwd + "/src", cwd + "/lib", sys.argv[1]]
import pytest

results = {}
traces = {}
failures = {}


def trace(frame, event, value):
    if event != "call":
        return
    co = frame.f_code
    if not co.co_filename.startswith(cwd + "/") or co.co_name.startswith("<"):
        return
    p = co.co_filename[len(cwd) + 1 :]
    if "test" in p or not p.endswith(".py"):
        return
    caller = frame.f_back
    key = (p, co.co_name, co.co_firstlineno, caller.f_code.co_filename == testfile)
    if len(seen) < 120:
        seen[key] = 1


def pytest_runtest_call(item):
    global testfile, seen
    testfile = str(item.path)
    seen = {}
    sys.setprofile(trace)


def pytest_runtest_makereport(item, call):
    if call.when != "call":
        return
    sys.setprofile(None)
    traces[item.nodeid] = list(seen)
    if call.excinfo:
        tb = call.excinfo.traceback
        failures[item.nodeid] = dict(
            error=call.excinfo.typename,
            lines=[
                (str(f.path)[len(cwd) + 1 :], f.lineno + 1)
                for f in tb
                if str(f.path).startswith(cwd + "/")
            ][-6:],
        )


def pytest_runtest_logreport(report):
    if report.when == "call" or report.failed:
        results[report.nodeid] = report.outcome


rc = pytest.main(
    [
        "-q",
        "-s",
        "--runxfail",
        "--disable-warnings",
        "--tb=short",
        "-p",
        "no:logging",
        "-p",
        "no:cacheprovider",
        "-c",
        "trace51.ini",
        "--rootdir=.",
        *sys.argv[4:],
    ],
    plugins=[sys.modules[__name__]],
)
print(
    "RESULT51"
    + json.dumps(dict(tests=results, rc=int(rc), trace=traces, failures=failures))
)
