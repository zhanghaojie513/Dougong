"""Check that the paired analyzer rejects damaged copies in memory; no model calls."""
import argparse
import copy
import json
from pathlib import Path
from unittest.mock import patch
import analyze_pairs


def check(directory, split="development"):
    original = analyze_pairs.read
    task = original(directory / 'manifest.json')['Tasks'][0]['Id']
    candidate_profile = directory / task / 'repeat-1/candidate/model-profile.json'
    request = directory / task / 'repeat-1/candidate/repair/request-01.json'
    mutations = [
        ('reject-incomplete', directory / 'report.json', lambda x: x.update(Complete=False)),
        ('reject-reserved-split', directory / 'manifest.json', lambda x: x.update(Split='final-holdout')),
        ('reject-changed-candidate', directory / 'manifest.json', lambda x: x.update(CandidateHash='0' * 64)),
        ('reject-profile-mismatch', candidate_profile, lambda x: x.update(Seconds=181)),
        ('reject-initial-tools-mismatch', request, lambda x: x.update(Tools=[])),
        ('reject-order-mismatch', directory / 'report.json', lambda x: x['Trials'].reverse()),
        ('reject-missing-trial', directory / 'report.json', lambda x: x['Trials'].pop()),
    ]
    if split == 'validation':
        mutations.append(('reject-unfrozen-validation-plan', directory / 'validation-plan.json', lambda x: x.update(CandidateHash='0' * 64)))
    results = []
    for name, target, mutate in mutations:
        def altered(path):
            data = original(path)
            if Path(path).resolve() == target.resolve():
                data = copy.deepcopy(data)
                mutate(data)
            return data
        with patch.object(analyze_pairs, 'read', side_effect=altered):
            try:
                analyze_pairs.analyze(directory, split)
            except AssertionError:
                results.append({'Name': name, 'Passed': True})
            else:
                results.append({'Name': name, 'Passed': False})
    (directory / 'analysis-negative-checks.json').write_text(json.dumps(results, indent=2) + '\n')
    assert all(r['Passed'] for r in results)
    print(f'PAIR ANALYSIS NEGATIVE CHECKS: {len(results)}/{len(results)}')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directory', type=Path)
    parser.add_argument('--split', choices=['development', 'validation'], default='development')
    args = parser.parse_args()
    check(args.directory, args.split)
