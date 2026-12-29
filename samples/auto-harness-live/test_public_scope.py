from pathlib import Path
from tempfile import TemporaryDirectory
from unittest import TestCase
from upstream.verify import score
from verify_upstream_sources import verify_public_scope


class PublicScopeTests(TestCase):
    def setUp(self):
        self.task = {'Problem': 'A negative count must raise ValueError.'}
        self.group = dict(repo='repo', path='repo/lib.py', api='_impl',
                          public_api='lib:convert', args=[[-1], [1]])

    def test_private_failure_does_not_override_public_contract(self):
        with TemporaryDirectory() as name:
            root = Path(name).resolve()
            file = root / self.group['path']
            file.parent.mkdir()
            file.write_text('def _impl(n): return n\ndef convert(n): return _impl(n)\n')
            self.assertEqual([-1, 1], score(root, self.group))
            file.write_text('def _impl(n): return n\ndef convert(n):\n'
                            '    if n < 0: raise ValueError()\n    return _impl(n)\n')
            self.assertEqual(['!ValueError', 1], score(root, self.group))
            file.write_text('def _impl(n): return n\n')
            with self.assertRaises(ValueError):
                score(root, self.group)

    def test_no_silent_fallback_or_smoke_drift(self):
        verify_public_scope(self.task, self.group, self.group)
        for entry in (None, 'lib:_impl', '_internal:call', 'lib:other'):
            with self.subTest(entry=entry), self.assertRaises(ValueError):
                verify_public_scope(self.task, dict(self.group, public_api=entry), self.group)

    def test_no_import_from_installed_library(self):
        with TemporaryDirectory() as name, self.assertRaises(ValueError):
            score(Path(name).resolve(), dict(self.group, public_api='math:sqrt'))

    def test_only_real_exceptions_receive_exception_markers(self):
        from upstream.public_check import call
        with self.assertRaises(ValueError):
            call(lambda: '!ValueError', 'lib:convert', [])
        with self.assertRaises(ValueError):
            call(abs, 'lib:convert', {'args': [-1]})
        self.assertEqual('!ValueError', call(int, 'lib:convert', ['bad']))

    def test_declared_exports_are_respected(self):
        with TemporaryDirectory() as name, self.assertRaises(ValueError):
            root = Path(name).resolve()
            file = root / self.group['path']
            file.parent.mkdir()
            file.write_text("__all__ = ['public']\ndef convert(n): return n\n")
            score(root, self.group)
