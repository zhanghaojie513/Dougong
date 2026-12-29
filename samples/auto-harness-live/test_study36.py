"""Check the study definition without local clones, model access or live receipts."""
import json
import runpy
import sys
from pathlib import Path
from unittest import TestCase
from unittest.mock import patch

UPSTREAM = Path(__file__).resolve().parent / 'upstream'


class Study36Tests(TestCase):
    study = 36
    empty_cases = set()

    @classmethod
    def setUpClass(cls):
        with patch.object(sys, 'path', [str(UPSTREAM), *sys.path]):
            definition = runpy.run_path(str(UPSTREAM / f'cases{cls.study}.py'))
        cls.cases = definition['cases']
        cls.smoke = definition['smoke']
        cls.labels = json.loads((UPSTREAM / f'coverage{cls.study}.json').read_bytes())
        cls.probes = json.loads((UPSTREAM / f'protection{cls.study}.json').read_bytes())

    def test_source_binding_and_split_balance(self):
        self.assertEqual(14, len(self.cases))
        self.assertEqual(14, len({label['fix'] for label in self.labels}))
        for i, ((problem, (_, rev, api, _, *_)), label) in enumerate(zip(self.cases, self.labels, strict=True), 1):
            self.assertEqual(f'issue-{i}', label['id'])
            self.assertTrue(label['fix'].startswith(rev))
            self.assertNotRegex(problem, rf'(?i)\b{api}\b')
            self.assertEqual(bool(i % 2), bool(label['witnesses']))
            contract = 'empty-list' if i in self.empty_cases else 'negative-raises'
            self.assertEqual(contract if i % 2 else 'control', label['contract'])

    def test_smoke_is_independent_of_grading_inputs(self):
        for ((_, (_, _, _, hidden, *_)), smoke) in zip(self.cases, self.smoke, strict=True):
            self.assertNotIn(smoke, hidden)
            self.assertGreaterEqual(len(hidden), 3)

    def test_probes_are_distinct_and_bound_to_upstream(self):
        self.assertEqual({label['id'] for label in self.labels}, set(self.probes))
        for i, (_, (repo, *_)) in enumerate(self.cases, 1):
            for site, probes in self.probes[f'issue-{i}'].items():
                self.assertRegex(site, rf'^{repo}/.+\.py@[1-9]\d*:\w+$')
                self.assertGreaterEqual(len(probes), 2)
                self.assertEqual(len(probes), len({json.dumps(p, sort_keys=True) for p in probes}))


class Study37Tests(Study36Tests):
    study = 37
    empty_cases = {13}


class Study38Tests(Study36Tests):
    study = 38

    def test_public_callables(self):
        from upstream.public_check import split_entry
        for problem, (_, _, _, _, after, public) in self.cases:
            self.assertIsNone(after)
            _, name = split_entry(public)
            self.assertNotRegex(problem, rf'(?i)\b{name}\b')
