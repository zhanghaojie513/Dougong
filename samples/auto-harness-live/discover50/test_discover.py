import unittest
from consensus import witnesses, passes, joint, evidence, measure, probe


class DiscoveryTests(unittest.TestCase):
    old = "def f(x): return x"
    good = "def f(x): return abs(x)"
    generator = "def cases(): return [([n],abs(n)) for n in range(-3,3)]"

    def test_executable(self):
        pairs = evidence(self.old, self.generator)
        self.assertEqual(len(pairs), 6)
        self.assertTrue(passes(self.good, pairs))
        self.assertFalse(passes(self.old, pairs))
        self.assertFalse(
            evidence(self.old, "def cases(): return [([n],n) for n in range(5)]")
        )
        self.assertFalse(evidence(self.old, self.generator + " + [([1],2)]"))

    def test_consensus(self):
        pairs = evidence(self.old, self.generator)
        self.assertFalse(joint(pairs, pairs))
        self.assertFalse(joint(pairs, [([1], ["int", -1]), ([4], ["int", 4])]))
        self.assertFalse(witnesses(self.old, [pairs], [self.good, self.old]))
        checked = witnesses(
            self.old,
            [pairs, [([1, 2], ["int", 1]), ([2], ["int", 6])]],
            [self.good, "def f(x): return max(x,-x)"],
        )
        self.assertEqual(len(checked), 5)

    def test_rejection(self):
        self.assertIsNone(probe("def cases(): import os; return []", None))
        self.assertIsNone(probe("def f(x): return x.__class__", [[1]]))
        self.assertNotEqual(
            probe("def f(): return (1,)", [[]]), probe("def f(): return [1]", [[]])
        )
        self.assertEqual(
            measure([dict(input=3, output=4), dict(error="lost")]),
            dict(attempts=2, known=7, unknown=1),
        )
