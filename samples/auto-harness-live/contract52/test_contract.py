import unittest
from assertions import transition, history, learn
from common import *
from unittest.mock import patch


class Contracts(unittest.TestCase):
    def test_changed_expectation_is_distinct_from_an_added_assertion(self):
        old = "def test_it():\n    self.assertEqual(f(1), 2)"
        self.assertEqual("replaced", transition(old, old.replace(", 2", ", 3")))
        self.assertEqual("extended", transition(old, old + "\n    assert g(2)==4"))
        self.assertEqual("other", transition(old, old.replace("f(1)", "f(0)")))
        self.assertEqual("unresolved", transition(old, None))

    def test_training_never_reads_the_repair_revision(self):
        calls = []

        def source(t, *args):
            calls.append(args)
            return {
                "log": b"a b issue",
                "a:tests.py": b"def test_x(): return 2\ndef test_y(): pass",
                "b:tests.py": b"def test_x(): return 1\ndef test_y(): pass",
            }["log" if args[0] == "log" else args[1]]

        with patch("history.git", side_effect=source):
            rows = history(dict(base="original", fix="forbidden", suite=["tests.py"]))
            self.assertEqual(len(rows), 2)
            self.assertIn("original", calls[0])
            self.assertNotIn("forbidden", str(calls))

    def test_no_split_is_not_proof(self):
        self.assertIsNone(learn([["a", [1], True], ["b", [1], False]]))

    def test_method_disambiguation(self):
        with patch(
            "harness.git",
            return_value=b"class C:\n    def x(self):\n        return 1\nclass D:\n    def x(self):\n        return 2",
        ):
            self.assertEqual(
                src(dict(name="x", line=5, base="b", path="p.py")),
                "def x(self):\n    return 2",
            )


    def test_review_requires_a_unique_complete_mapping(self):
        from normalize import normalize
        message = dict(stop="end_turn", text='[["test_one","keep","contract"]]')
        self.assertEqual(normalize(["a::test_one"],message), {"a::test_one":"keep"})
        self.assertEqual(normalize(["a::test_one","b::test_one"],message), {})
        self.assertEqual(normalize(["a::test_one","b::test_two"],message), {})

if __name__ == "__main__":
    unittest.main()
