import unittest
from compose import mine
from verify55 import compare

SOURCE = """
class Pair:
    def test_write(self):
        obj = Widget()
        obj.data = b'example'
        out = obj.write()
        assert out == self.fixture
    def test_read(self):
        obj = read(self.fixture)
        assert obj.data == b'example'
"""
BOTH = {("Pair", "test_write"), ("Pair", "test_read")}


class CompositionTests(unittest.TestCase):
    def test_join(self):
        ((_, seed, body),) = mine(SOURCE, BOTH)
        self.assertEqual(seed, b"example")
        self.assertIn("obj.data = sample", body)
        self.assertIn("assert read(out).data == sample", body)
        self.assertNotIn("fixture", body)

    def test_unverified_origin(self):
        self.assertFalse(list(mine(SOURCE, {("Pair", "test_read")})))

    def test_mismatched_evidence(self):
        for value in ("self.other", "self.fixture, extra"):
            self.assertFalse(
                list(mine(SOURCE.replace("read(self.fixture)", f"read({value})"), BOTH))
            )
        self.assertFalse(
            list(mine(SOURCE.replace("== b'example'", "== b'other'"), BOTH))
        )

    def test_confusion(self):
        self.assertEqual(
            compare([(False, True), (True, False), (True, False)]),
            dict(accepted=0, rejected=0, false_accept=2, false_reject=1),
        )


if __name__ == "__main__":
    unittest.main()
