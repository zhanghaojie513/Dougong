"""Offline stratification checks. No benchmark labels enter model context."""
import json
import re
from pathlib import Path


def verify_coverage(tasks, refs, history, labels, selected):
    if len(tasks) != 14 or len(labels) != 14 or set(selected) != {t['Id'] for t in tasks}:
        raise ValueError('Incomplete coverage evidence')
    lessons = {h['Commit']: h['Change'] for h in history}
    contracts = {
        'negative-raises': (r'(?m)^\+ +if \w+ < 0:\n\+ +raise ValueError\b', '!ValueError'),
        'empty-list': (r'(?m)^\+ +if not \w+:\n\+ +return \[\]$', []),
        'empty-search': (r'(?m)^\+ +if not \w+:\n\+ +return -1$', -1),
    }
    for task, label in zip(tasks, labels, strict=True):
        key = task['Id']
        group, = refs[key]['groups']
        if label['id'] != key or group['fix'] != label['fix'] or not label['reason']:
            raise ValueError(f'Unbound label {key}')
        witnesses = label['witnesses']
        if label['contract'] == 'control':
            if witnesses:
                raise ValueError(f'Mislabeled control {key}')
        else:
            pattern, outcome = contracts[label['contract']]
            if not witnesses or any(not re.search(pattern, lessons[w]) for w in witnesses):
                raise ValueError(f'Missing contract witness {key}')
            failures = [x for x, passed in zip(group['after'], group['bits'], strict=True) if not passed]
            if not failures or any(value != outcome for value in failures):
                raise ValueError(f'Unexpected reference outcome {key}')
        if len(selected[key]) > 1 or not set(selected[key]).issubset(witnesses):
            raise ValueError(f'Unexpected transfer {key}')
    for split, rows in [('development', labels[:10]), ('held', labels[10:12]), ('transfer', labels[12:])]:
        covered = sum(bool(r['witnesses']) for r in rows)
        hits = sum(bool(selected[r['id']]) for r in rows)
        if covered * 2 != len(rows) or (split == 'development' and hits == 0):
            raise ValueError(f'Invalid coverage or no development exposure in {split}')
        print(split, 'covered', covered, 'of', len(rows), 'retrieved', hits, 'controls exposed', 0)


def audit_projection(home, output):
    number = home.name.removeprefix('study-')
    labels = Path(__file__).parent/'upstream'/f'coverage{number}.json'
    if not labels.exists():
        return
    selected = {}
    for line in output.splitlines():
        if line.startswith('retrieval '):
            _, key, value = line.split(' ', 2)
            if key in selected:
                raise ValueError('Duplicate retrieval')
            selected[key] = json.loads(value)
    batch = json.loads((home/'batch.json').read_bytes())
    verify_coverage(batch['Tasks'], json.loads((home/'reference.json').read_bytes()),
                    batch['Experience'], json.loads(labels.read_bytes()), selected)
