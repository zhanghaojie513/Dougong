"""Independent adversarial tests for audit_cohort_history.py and verify_upstream_sources.py."""
import hashlib
import json
import subprocess
import sys
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest import TestCase
from unittest.mock import patch

import audit_cohort_history
import verify_upstream_sources


class CohortAuditAdversarialTests(TestCase):
    def test_sound_study19_does_not_conflict_with_itself_and_study20_loads_cases_py(self):
        with TemporaryDirectory() as directory:
            folder = Path(directory) / 'study-20'
            folder.mkdir()
            # 35ba618 is in cases.py (study 19)
            (folder / 'reference.json').write_text(json.dumps({
                'issue-1': {'groups': [{'repo': 'JavaScript', 'fix': '35ba618000000000000000000000000000000000'}]}
            }))
            self.assertEqual({'issue-1': [19]}, audit_cohort_history.audit(folder))

    def test_bug16a_audit_handles_non_numeric_study_suffix(self):
        with TemporaryDirectory() as directory:
            folder = Path(directory) / 'study-34-supplement'
            folder.mkdir()
            (folder / 'reference.json').write_text(json.dumps({
                'issue-1': {'groups': [{'repo': 'Python', 'fix': '5386e4900b83a7f26a46507f20a46b6c9bf25f77'}]}
            }))
            self.assertEqual({'issue-1': [1]}, audit_cohort_history.audit(folder))

    def test_bug16b_verify_ignores_sibling_non_numeric_study_dirs(self):
        with TemporaryDirectory() as directory:
            root = Path(directory)
            repo = root / 'Python'
            repo.mkdir()
            for cmd in (['init', '-q'], ['config', 'user.email', 't@e.invalid'], ['config', 'user.name', 'T']):
                subprocess.check_call(['git', '-C', str(repo), *cmd])
            (repo / 'a.py').write_text('x=1\n')
            subprocess.check_call(['git', '-C', str(repo), 'add', '.'])
            subprocess.check_call(['git', '-C', str(repo), '-c', 'commit.gpgsign=false', 'commit', '-qm', 'base'])
            base = subprocess.check_output(['git', '-C', str(repo), 'rev-parse', 'HEAD'], text=True).strip()
            (repo / 'a.py').write_text('x=2\n')
            subprocess.check_call(['git', '-C', str(repo), 'add', '.'])
            subprocess.check_call(['git', '-C', str(repo), '-c', 'commit.gpgsign=false', 'commit', '-qm', 'fix'])
            fix = subprocess.check_output(['git', '-C', str(repo), 'rev-parse', 'HEAD'], text=True).strip()

            wrap = root / 'wrap'
            wrap.mkdir()
            for cmd in (['init', '-q'], ['config', 'user.email', 't@e.invalid'], ['config', 'user.name', 'T']):
                subprocess.check_call(['git', '-C', str(wrap), *cmd])
            (wrap / 'Python').mkdir()
            (wrap / 'Python/a.py').write_text('x=1\n')
            subprocess.check_call(['git', '-C', str(wrap), 'add', '.'])
            subprocess.check_call(['git', '-C', str(wrap), '-c', 'commit.gpgsign=false', 'commit', '-qm', 'wrap'])
            wrap_base = subprocess.check_output(['git', '-C', str(wrap), 'rev-parse', 'HEAD'], text=True).strip()

            # Sibling non-numeric study dir with reference.json
            sibling = root / 'study-34-supplement'
            sibling.mkdir()
            (sibling / 'reference.json').write_text('{}')

            study = root / 'study-35'
            study.mkdir()
            batch = {'Experience': [], 'Tasks': [{'Id': 'issue-1', 'Locations': {}, 'Upstream': True, 'SymptomOnly': True,
                'Plan': {'Repository': str(wrap), 'BaseCommit': wrap_base, 'AllowedFiles': []}}]}
            ref = {'issue-1': {'groups': [{'repo': 'Python', 'base': base, 'fix': fix, 'path': 'Python/a.py',
                'before': [False], 'after': [True], 'bits': [False]}]}}
            (study / 'batch.json').write_text(json.dumps(batch))
            (study / 'training.json').write_text('[]')
            (study / 'reference.json').write_text(json.dumps(ref))
            seal = {str(study / n): hashlib.sha256((study / n).read_bytes()).hexdigest()
                    for n in ('batch.json', 'training.json', 'reference.json')}
            (study / 'seal.json').write_text(json.dumps(seal))

            with patch('audit_cohort_history.audit', return_value={}):
                verify_upstream_sources.verify(study)

    def test_bug17a_audit_uppercase_hex_still_detects_overlap(self):
        with TemporaryDirectory() as directory:
            folder = Path(directory) / 'study-34'
            folder.mkdir()
            (folder / 'reference.json').write_text(json.dumps({
                'issue-1': {'groups': [{'repo': 'Python', 'fix': '5386E4900B83A7F26A46507F20A46B6C9BF25F77'}]}
            }))
            self.assertEqual({'issue-1': [1]}, audit_cohort_history.audit(folder))

    def test_bug17b_audit_handles_future_study_number_beyond_existing_cases(self):
        with TemporaryDirectory() as directory:
            folder = Path(directory) / 'study-36'
            folder.mkdir()
            (folder / 'reference.json').write_text(json.dumps({
                'issue-1': {'groups': [{'repo': 'Python', 'fix': '5386e4900b83a7f26a46507f20a46b6c9bf25f77'}]}
            }))
            # 5386e490 appears in both cases1.py (study 1) and cases34.py (study 34).
            self.assertEqual({'issue-1': [1, 34]}, audit_cohort_history.audit(folder))

    def test_bug17c_audit_does_not_duplicate_sys_path(self):
        with TemporaryDirectory() as directory:
            folder = Path(directory) / 'study-2'
            folder.mkdir()
            (folder / 'reference.json').write_text(json.dumps({}))
            before = len(sys.path)
            audit_cohort_history.audit(folder)
            after1 = len(sys.path)
            audit_cohort_history.audit(folder)
            after2 = len(sys.path)
            self.assertEqual(after1, after2)
