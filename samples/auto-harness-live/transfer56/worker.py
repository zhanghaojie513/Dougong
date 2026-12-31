"""Executed only inside the disposable test sandbox."""

import json, sys, os, resource

resource.setrlimit(resource.RLIMIT_CPU, (16, 18))
sys.path[:0] = [os.getcwd(), os.getcwd() + "/src", sys.argv[1]]
import importlib.util

if importlib.util.find_spec("_distutils_hack"):
    import _distutils_hack.override
import pytest

path, name = sys.argv[2:4]
results = {}
calls = {}
examples = []
current = None
origins = {}
track_origins = bool(os.environ.get("TRACE_TEST_ORIGINS"))


def trace(frame, event, value):
    if (
        event != "call"
        or frame.f_code.co_name != name
        or frame.f_code.co_firstlineno != int(os.environ["TARGET_LINE"])
        or frame.f_code.co_filename != os.path.abspath(path)
    ):
        return
    caller = frame.f_back
    if track_origins and current:
        ancestor = caller
        testfile = os.path.abspath(current.split("::", 1)[0])
        while ancestor:
            co = ancestor.f_code
            if co.co_filename == testfile and co.co_name.startswith("test"):
                origins.setdefault(current, set()).add(
                    co.co_qualname.replace(".", "::")
                )
            ancestor = ancestor.f_back
    where = os.path.relpath(caller.f_code.co_filename) + ":" + str(caller.f_lineno)
    calls.setdefault(current, set()).add(where)
    if len(examples) < 5:
        values = {
            k: v
            for k, v in frame.f_locals.items()
            if type(v) in (str, int, float, bool, type(None))
        }
        example = [where, str(values)[:160]]
        if example not in examples:
            examples.append(example)


def pytest_runtest_setup(item):
    global current
    current = item.nodeid
    sys.setprofile(trace)


def pytest_runtest_logreport(report):
    if report.when == "call" or report.failed:
        results[report.nodeid] = report.outcome


def pytest_runtest_teardown(item):
    sys.setprofile(None)


rc = pytest.main(
    [
        "-q",
        "-s",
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
    + json.dumps(
        dict(
            rc=int(rc),
            tests=results,
            calls={k: sorted(v) for k, v in calls.items()},
            examples=examples,
            **(
                dict(origins={k: sorted(v) for k, v in origins.items()})
                if track_origins
                else {}
            ),
        )
    )
)
