from pathlib import Path
import unittest
from unittest.mock import patch
from audit58 import extract
from joint import extension, keywords, joint_patch
from verify58 import choose
import json


class ScopeTests(unittest.TestCase):
    def test_call_binding(self):
        t = {"base": "v"}
        r = {
            "tests": {"a": "failed"},
            "sites": {"a": [["tests/x.py", 1, "b.py:amount"]]},
            "errors": {"a": "AssertionError"},
            "failure_sites": {"a": ["tests/x.py", 1]},
        }
        with patch("audit58.git", return_value=b"assert amount(10)==20"):
            (row,) = extract(t, r, {"b.py:amount"})
            self.assertEqual(row["Failure"], "AssertionError")
            r["failure_sites"]["a"][1] = 2
            self.assertNotIn("Failure", extract(t, r, {"b.py:amount"})[0])
            self.assertFalse(extract(t, r, {"other.py:amount"}))
        with patch("audit58.git", return_value=b"assert amount(10)==amount(20)"):
            self.assertFalse(extract(t, r, {"b.py:amount"}))

    def test_interface(self):
        a = "def f(x):\n    return x"
        b = "def f(x, *, extra=False):\n    return x + extra"
        self.assertEqual(extension(a, b), {"extra"})
        for default in ["x", "g()"]:
            with self.assertRaises(ValueError):
                extension(a, b.replace("False", default))
        self.assertEqual(keywords("f(x,extra=True)", "f"), {"extra"})

    def test_two_files_required_for_new_interface(self):
        items = [
            (
                "a.py:g",
                "def g(x):\n    return f(x)",
                "def g(x):\n    return f(x, extra=True)",
            ),
            (
                "b.py:f",
                "def f(x):\n    return x",
                "def f(x, *, extra=False):\n    return x + extra",
            ),
        ]
        surface = dict(
            slots=[dict(key=k, text=old, start=0) for k, old, _ in items],
            links=[["a.py:g", "b.py:f"]],
        )
        body = [
            dict(id=i, first=1, last=2, text=new) for i, (_, _, new) in enumerate(items)
        ]
        task = dict(repo="team/app", base="before")

        def attempt(data):
            return joint_patch(task, dict(stop="end_turn", text=json.dumps(data)))

        with patch("joint.job", return_value=Path(".")), patch(
            "generate.job", return_value=Path(".")
        ), patch("generate.read", return_value=surface), patch(
            "joint.read", return_value=surface
        ), patch(
            "edit.source",
            side_effect=lambda org, rev, path: items[int(path == "b.py")][1],
        ):
            self.assertEqual(len(attempt(body)[0]), 2)
            self.assertIsNone(attempt(body[1:]))
            surface["links"] = []
            self.assertIsNone(attempt(body))

    def test_choose_sees_only_past(self):
        self.assertEqual(choose([]), "single")
        self.assertEqual(
            choose([dict(Solver="single", Retained=True, Tokens=120)]), "graph"
        )


if __name__ == "__main__":
    unittest.main()
