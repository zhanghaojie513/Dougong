from pathlib import Path
import sys, time, collections, concurrent.futures as cf, re

folder = Path(__file__).resolve().parent
sys.path.insert(0, str(folder.parent / "transfer56"))
from select56 import excluded
import harness

harness.root = folder.parents[2] / "artifacts/transfer57"
from harness import *
from dispatch import request, send, models, patch

harness.home = folder
from mine import words


def job(t):
    p = root / "work" / t["base"]
    p.mkdir(exist_ok=True, parents=True)
    return p


def production(p):
    return (
        bool(re.fullmatch(r"[\w./-]+\.py", p))
        and not p.startswith(("/", "-"))
        and ".." not in p
        and not re.search(r"(^|/)(test|example|doc|bench|setup|conftest|vendor)", p)
        and not excluded.search(p)
    )


def graph(r):
    count = collections.Counter()
    edges = collections.Counter()
    for k, (calls, links, _) in r["trace"].items():
        if r["tests"].get(k) != "passed":
            continue
        count.update(calls)
        edges.update(tuple(x) for x in links)
    return count, edges


def cross(e):
    return e[0].split(":")[0] != e[1].split(":")[0]


def stable(t, change=None, blind=False, origins=False):
    a = run(t, change, blind, origins=origins)
    b = run(t, change, blind, origins=origins)
    check(
        a["tests"] == b["tests"]
        and a["errors"] == b["errors"]
        and graph(a) == graph(b),
        "unstable",
    )
    return a, b
