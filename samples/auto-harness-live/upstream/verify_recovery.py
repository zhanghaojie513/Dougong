"""Check the reconstructed task definitions against locally recovered evidence."""
import importlib
import json
from pathlib import Path
import re

def verify():
    history = Path(__file__).resolve().parents[3] / 'docs' / 'auto-harness-history'
    targets = json.loads((history / 'study-19' / 'targets.json').read_text())
    pins = {}
    for manifest in history.glob('*.sha256'):
        for line in manifest.read_text().splitlines():
            digest, path = line.split()
            if not re.fullmatch('[0-9a-f]{64}', digest) or path in pins:
                raise ValueError(line)
            pins[path] = digest
    for number in range(1, 20):
        module = importlib.import_module(f'cases{number}' if number < 19 else 'cases')
        if len(module.cases) != 14 or f'artifacts/upstream/study-{number}-evidence.zip' not in pins:
            raise ValueError(f'Incomplete study {number}')
        for report, *groups in module.cases:
            if not report or not groups:
                raise ValueError(report)
            for repo, revision, api, inputs in groups:
                if not repo or not revision or not api or not inputs:
                    raise ValueError((number, api))
    count = 0
    for i, ((report, group), row) in enumerate(zip(module.cases, targets, strict=True), 1):
        repo, revision, api, inputs = group
        repo = {"Python": "py", "JavaScript": "js"}.get(repo, repo)
        if [i, report, repo, revision, api, inputs] != [
            row[k] for k in ('issue', 'report', 'repository', 'revision', 'api', 'inputs')
        ] or len(row['before']) != len(inputs):
            raise ValueError(f'Study 19 issue {i}')
        count += len(inputs)
    audit = (history / 'study-19' / 'audit.txt').read_text().splitlines()[0]
    if audit.split()[1] != pins['artifacts/upstream/study-19-evidence.zip']:
        raise ValueError('Archive digest differs from audit log')
    print(f'19 batches of 14 definitions, {count} study-19 inputs, {len(pins)} recorded hashes. No ZIP contents checked.')

if __name__ == '__main__':
    verify()
