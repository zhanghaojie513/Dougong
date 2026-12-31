"""Parent-only runner. Never loads the curator's labels."""

from select56 import *
import harness
from dispatch import request, patch, models, send

harness.home = folder


def exact(t, change=None, blind=False):
    return stable(dict(t, trace_line=t["line"]), change, blind)


def simplify(r):
    return {k: r[k] for k in ("tests", "calls")}


def observations(r):
    return [
        dict(Test=k, Outcome=v, Covered=k in r["calls"])
        for k, v in sorted(r["tests"].items())
    ]


def run_dir(t):
    path = root / "jobs" / t["base"]
    path.mkdir(parents=True, exist_ok=True)
    return path
