import unittest
from unittest.mock import patch
from edit import modified
from delta import review
from sensitivity import compare
from verify57 import read, report


class EditTests(unittest.TestCase):
    def setUp(self):
        self.task = dict(repo="org/repo", base="old")
        self.slots = [
            dict(key=f"{key}.py:{key}", start=0, text=f"def {key}(x):\n    return x")
            for key in "ab"
        ]
        self.edits = [dict(id=i, old="return x", new="return x + 1") for i in range(2)]
        source = patch(
            "edit.source",
            side_effect=lambda repo, base, path: self.slots["ab".index(path[0])]["text"]
            + "\n",
        )
        source.start()
        self.addCleanup(source.stop)

    def test_atomic_two_files(self):
        files = modified(self.task, self.slots, self.edits)
        self.assertEqual(set(files), {"a.py", "b.py"})
        for old, new in files.values():
            self.assertEqual(new, old.replace(b"return x", b"return x + 1"))

    def test_stale_slot_fails_batch(self):
        self.slots[1]["start"] = 1
        with self.assertRaises(ValueError):
            modified(self.task, self.slots, self.edits)

    def test_overlapping_replacements(self):
        with self.assertRaises(ValueError):
            modified(self.task, self.slots, self.edits * 2)

    def test_prefix_does_not_exempt_changed_code(self):
        old = 'def f(x):\n    y = getattr(x,"value")\n    return y'
        self.assertTrue(review(old, old + " + 1"))
        self.assertFalse(review(old, old + ' + getattr(x,"other")'))
        self.assertFalse(review(old, old.replace("value", "other")))

    def test_original_paired_route(self):
        tasks = read(report / "results.json")["tasks"]
        self.assertEqual(compare(tasks, [False] * len(tasks)), (0, 3757))


if __name__ == "__main__":
    unittest.main()
