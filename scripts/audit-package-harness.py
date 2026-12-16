"""Recompute package inventory and trial results from a standalone CLI archive without a provider."""
import argparse
import base64
import hashlib
import io
import json
from pathlib import Path
import zipfile


def digest(data):
    return hashlib.sha256(data).hexdigest().upper()


def inventory(data):
    with zipfile.ZipFile(io.BytesIO(data)) as z:
        entries = [dict(path=i.filename, bytes=i.file_size, sha256=digest(z.read(i)))
                   for i in sorted(z.infolist(), key=lambda i: i.filename.encode('utf-16-be'))]
    return dict(sha512=base64.b64encode(hashlib.sha512(data).digest()).decode(), entries=entries)


def audit(root, expected_head=None):
    previous = None
    seen = set()
    history = sorted((root/'history').glob('*.json'))
    assert history, 'No archive'
    for number, path in enumerate(history):
        data = path.read_bytes()
        record = json.loads(data)
        assert record['Schema'] == 1 and record['Previous'] == previous
        previous = digest(data)
        assert path.name == f'{number:010}-{previous}.json'
        files = record['Files']
        for key in set(files.values()) - seen:
            assert len(key) == 64 and all(c in '0123456789ABCDEF' for c in key)
            assert digest((root/'objects'/key).read_bytes()) == key
            seen.add(key)
    assert expected_head is None or previous == expected_head, 'Unexpected head'

    def read(path):
        return (root/'objects'/files[path]).read_bytes()

    def load(path):
        return json.loads(read(path))

    manifests = {}
    for path in files:
        if path.startswith('inputs/'):
            assert path == 'inputs/' + files[path] + '.nupkg'
            manifests[files[path]] = inventory(read(path))

    reports = {}
    for path in files:
        if not path.startswith('reports/'):
            continue
        row = load(path)
        score = row['score']
        evidence = row['Binding']['SessionId']
        assert path == f'reports/{evidence}.json' and score['EvidenceId'] == evidence
        reports[evidence] = row
        if 'run' not in row:
            assert not score['Completed'] and not score['Passed']
            continue
        run = row['run']
        trace = run['Trace']
        assert digest(run['Output'].encode()) == trace['OutputHash']
        assert digest(run['NativeText'].encode()) == trace['NativeHash']
        if score['Completed']:
            assert len(row['Bills']) == trace['Requests'] <= 12
            assert sum(row['Bills']) == score['Metrics']['Usage']['Tokens']
        try:
            output = json.loads(run['Output'])
        except ValueError:
            output = None
        expected = manifests[row['task']['Id']]
        calls = trace['Calls']
        source = len(calls) == 1 and calls[0]['ToolId'] == 'inspect_package' and calls[0]['Outcome'] == 0
        checks = {c['Name']: c['Passed'] for c in score['Checks']}
        assert checks == dict(source=source, json=isinstance(output, dict), integrity=output == expected)
        assert score['Passed'] == (score['Completed'] and all(checks.values()))
        if trace['ProjectedTool']:
            assert calls[0]['ContentHash'] == trace['OutputHash']
    events = []
    for path in files:
        if path.startswith('events/'):
            event = load(path)
            report = reports[event['Id']]
            assert report['score'] == event['Score'] and report['Binding'] == event['Binding']
            assert report['task']['Id'] == event['Input'] and read('roles/'+event['Input']) == b'serving'
            events.append(event)

    runs = []
    for path in files:
        if not path.startswith('store/runs/') or not path.endswith('/journal.json'):
            continue
        journal = load(path)
        plan = journal['plan']
        dev = {t['id'] for t in plan['developmentTasks']}
        holdout = set(plan['validationEvidenceIds'])
        assert not dev & holdout and holdout == {t['id'] for t in plan['validationTasks']}
        assert all(read('roles/'+key) == b'reserve' for key in holdout)
        gates = plan['gates']
        assert (gates['minimumDevelopmentQualityGain'], gates['maximumDurationRatio'], gates['maximumTokenRatio']) == (.05, 1.5, 1.25)
        groups = {}
        for trial in journal['trials']:
            report = reports[trial['id']]
            assert report['task']['Id'] == trial['taskId']
            assert trial['version']['contentHash'] == report['Binding']['Version']['ContentHash']
            assert trial['result']['passed'] == report['score']['Passed']
            arm = 'original' if trial['version'] == journal['active']['version'] else 'candidate'
            key = ('dev' if trial['taskId'] in dev else 'holdout') + '-' + arm
            groups.setdefault(key, {})[trial['taskId']] = report['score']
        run_id = journal['id']
        package = f'deliveries/{run_id}/harness.zip'
        if package in files:
            assert files[package] == load(f'deliveries/{run_id}/receipt.json')['hash']
            with zipfile.ZipFile(io.BytesIO(read(package))) as z:
                assert digest(z.read('bundle.json')) == journal['result']['candidate']['contentHash']
            for group, tasks, gain in [('dev', dev, .05), ('holdout', holdout, 0)]:
                old, new = (groups[group+'-'+a] for a in ['original', 'candidate'])
                assert old.keys() == new.keys() == tasks
                for key in old:
                    def passing(score):
                        return {c['Name'] for c in score['Checks'] if c['Passed']}
                    assert passing(old[key]) <= passing(new[key])
                    assert old[key]['Completed'] and new[key]['Completed']
                assert sum(new[k]['Passed'] - old[k]['Passed'] for k in tasks) >= len(tasks)*gain
                for metric, ratio in [(lambda m: m['ElapsedSeconds'], 1.5), (lambda m: m['Usage']['Tokens'], 1.25)]:
                    assert sum(metric(v['Metrics']) for v in new.values()) <= ratio*sum(metric(v['Metrics']) for v in old.values())
        runs.append(dict(id=run_id, stage=journal['stage'], tokens=journal['tokens'], delivered=package in files,
                         passed={k: sum(v['Passed'] for v in group.values()) for k, group in groups.items()}))
    return dict(head=previous, snapshots=len(history), packages=len(manifests), events=len(events),
                passed=sum(e['Score']['Passed'] for e in events), runs=runs,
                revision=load('store/active/package-inventory.json')['revision'])


if __name__ == '__main__':
    if not __debug__:
        raise RuntimeError('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('archive', type=Path)
    parser.add_argument('--head')
    args = parser.parse_args()
    print(json.dumps(audit(args.archive, args.head), indent=2))
