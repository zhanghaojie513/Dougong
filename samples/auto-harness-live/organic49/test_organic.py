import unittest
from verify import accepts, fault, style
from finite import unique_verified


class VerificationTests(unittest.TestCase):
    def test_ambiguous(self):
        for y in ("{x} {y}", "{a} {a}"):
            self.assertFalse(accepts(dict(source="{a} {b}", before=y), "{a} {b}"))

    def test_preserve_literal_and_existing_order(self):
        r = dict(source="{a} {b}", before="text {b} {bad}")
        self.assertTrue(accepts(r, "text {b} {a}"))
        for z in ("other {b} {a}", "text {a} {b}", "text {b} {b}", None):
            self.assertFalse(accepts(r, z))

    def test_grammar(self):
        for x in (
            "{a.x}",
            "{a[0]}",
            "{a:1000000000}",
            "{}",
            "{a!r}",
            "{{a}}",
            "%(x)1024s",
        ):
            self.assertIsNone(style(x))
        self.assertTrue(fault("{0}", "{1}"))
        self.assertTrue(accepts(dict(source="%(a)s", before="%(x)s"), "%(a)s"))

    def test_search_abstains(self):
        self.assertIsNone(unique_verified(range(9), lambda i: i == 1, 8))
        self.assertIsNone(unique_verified([1, 2], bool, 2))
        self.assertIsNone(unique_verified([], bool, 2))
        self.assertEqual(2, unique_verified([0, 2, 2], bool, 3))
