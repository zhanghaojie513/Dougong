"""Reproduce coverage selection without access to the held-out test file list."""
from common import *
from discover import discover

if __name__ == "__main__":
    for task in read(here / "holdout.json"):
        source = {key: task[key] for key in ("repo", "base", "path", "name", "line")}
        match = discover(source)
        check(match and [match["path"]] == task["suite"], "coverage drift")
        print(task["repo"], match)
