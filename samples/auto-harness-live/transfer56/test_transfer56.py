import ast
import unittest
from claims import comparisons, key
from verify56 import compare
from score import retained


class EvidenceTests(unittest.TestCase):
    def test_both_comparison_styles(self):
        tests = ast.parse("assert f(3) == 'ok'\nself.assertEqual('ok',f(3))")
        (a, b), (c, d) = comparisons(tests)
        self.assertEqual(key(a, b), key(d, c))
        self.assertIsNotNone(key(a, b))

    def test_dynamic_values_do_not_create_answers(self):
        for text in ("assert f(x)==3", "assert f(1)==g(1)", "assert f(**x)==3"):
            ((a, b),) = comparisons(ast.parse(text))
            self.assertIsNone(key(a, b))

    def test_input_types_are_part_of_identity(self):
        (a, b), (c, d) = comparisons(ast.parse("assert f(True)==2\nassert f(1)==2"))
        self.assertNotEqual(key(a, b), key(c, d))

    def test_missing_test_or_call_cannot_be_preservation(self):
        old = dict(tests={"a": "passed"}, calls={"a": ["site"]})
        self.assertTrue(retained(old, old))
        for other in (
            None,
            dict(tests={}, calls={}),
            dict(old, calls={}),
            dict(old, tests={"a": "failed"}),
        ):
            self.assertFalse(retained(old, other))

    def test_omitting_largest_saving_can_reverse_result(self):
        a = dict(success=True, input=2, output=8)
        b = dict(a, output=1)
        c = dict(a, output=9)
        r = compare([dict(rows=[a, a, b]), dict(rows=[a, a, c])], 0)
        self.assertEqual((6, -1), (r["saved"], r["worstOmission"]))


if __name__ == "__main__":
    unittest.main()
