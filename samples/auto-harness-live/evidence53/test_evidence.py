from pathlib import Path

(Path(__file__).resolve().parents[3] / "artifacts/transfer53").mkdir(
    parents=True, exist_ok=True
)
import unittest
from unittest.mock import patch as mock_patch
from contracts import assertions
from forecast import fit, evaluate
from order import replay
from trial import choose, decode, here, read
from review import shortlist


class EvidenceTests(unittest.TestCase):
    def test_identity(self):
        old = assertions("def test_val():\n assert f(1)==2")
        new = assertions("def test_val():\n assert f(1)==4\n assert f(2)==1")
        self.assertEqual(
            [("::test_val", "f(1)")], [k for k in old if k in new and old[k] != new[k]]
        )

    def test_ambiguity(self):
        self.assertFalse(
            assertions(
                "def test_val():\n assert f(1)==2\n assert f(1)==3\n assert f(x)==3"
            )
        )

    def test_reverse(self):
        self.assertEqual(
            list(assertions("def test_a():\n self.assertEqual(5, f(a=1))").values()),
            ["5"],
        )

    def test_no_positive(self):
        self.assertIsNone(fit([[([1], False)]], True))
        self.assertEqual(evaluate(None, [([1], True)])["fn"], 1)

    def test_learning(self):
        rows = [([1], False), ([2], True)]
        self.assertEqual(fit([rows], True), [0, 2])
        self.assertEqual(fit([rows], False), [0, 2])

    def test_issue_only(self):
        self.assertEqual(
            shortlist(
                "Finnish",
                {("Other", "f(1)"): "2", ("TestFinnishLocale", "f(2)"): "3"},
                1,
            ),
            [("TestFinnishLocale", "f(2)")],
        )

    def test_leakage(self):
        for name in ("tasks", "extra"):
            for t in read(here / (name + ".json")):
                self.assertFalse({"fix", "tests", "patch", "passed"} & t.keys())
                self.assertTrue(t["suite"])

    def test_dispatch(self):
        hist = [
            dict(mode="edit", size=10, safe=True, tokens=8),
            dict(mode="compact", size=10, safe=False, tokens=8),
        ]
        self.assertEqual(choose([]), "edit")
        self.assertEqual(choose(hist[:1]), "compact")
        self.assertEqual(choose(hist), "edit")
        self.assertEqual(choose([dict(r, passed=not r["safe"]) for r in hist]), "edit")

    def test_permutation(self):
        a = dict(size=10, safe=True, tokens=5, passed=True)
        b = dict(a, passed=False, tokens=1)
        r = replay([dict(arms=dict(edit=a, compact=b))] * 3)
        self.assertEqual((6, 0), (r["orders"], r["both"]))

    def test_compact(self):
        with mock_patch("trial.src", return_value="def f(a):\n    return a"):
            for text in [
                '[true,2,""]',
                '[2,3,"    return 3"]',
                '[1,2,"def g(): pass"]',
            ]:
                self.assertIsNone(
                    decode({}, "compact", dict(text=text, stop="end_turn"))
                )
            self.assertIsNotNone(
                decode(
                    {}, "compact", dict(text='[2,2,"    return a+1"]', stop="end_turn")
                )
            )


if __name__ == "__main__":
    unittest.main()
