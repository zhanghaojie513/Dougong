import unittest
from unittest.mock import patch as mock
from dispatch import patch
from discover import discover
from online import context


class TraceTests(unittest.TestCase):
    @mock("dispatch.src", return_value="def f(x): return x + 1")
    def test_only_exact_disjoint_edits(self, _):
        def apply(text):
            return patch({}, "edit", dict(text=text, stop="end_turn"))

        self.assertEqual(apply('[{"old":"1","new":"2"}]'), "def f(x): return x + 2")
        self.assertIsNone(apply('[{"old":"x","new":"2"}]'))
        self.assertIsNone(apply('[{"old":"1","new":"2"},{"old":"+ 1","new":"- 1"}]'))
        self.assertIsNone(apply('[{"old":"f(x)","new":"f(y)"}]'))

    @mock("discover.rank", return_value=["a", "b", "c"])
    @mock("discover.run")
    def test_rejects_missing_coverage_and_unstable_calls(self, run, _):
        r = dict(tests={"case": "passed"}, calls={"case": ["file:1"]})
        empty = dict(r, calls={})
        run.side_effect = [empty, r, empty, r, r]
        self.assertEqual(discover({})["path"], "c")

    def test_no_unstable_context(self):
        a = dict(
            tests={"case": "passed"},
            calls={"case": ["file:1"]},
            examples=[["file:1", "x"]],
        )
        self.assertIsNone(context(dict(path="file"), a, dict(a, examples=[])))
        self.assertIsNone(context(dict(path="file"), a, dict(a, calls={})))


if __name__ == "__main__":
    unittest.main()
