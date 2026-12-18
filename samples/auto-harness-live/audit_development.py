"""Offline audit of the frozen 14-file review campaign. Run from the SDK checkout."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys

if not __debug__:
    raise RuntimeError("Run without -O")
base = Path(sys.argv[1]).resolve()
service, = (base/'.dougong-desktop/auto-harness/service').glob('*/contract.json')
root = service.parent


def read(path):
    return json.loads(path.read_bytes())


def sha(data):
    return hashlib.sha256(data).hexdigest().upper()


def git(*args):
    return subprocess.check_output(['git', *args])


meta = read(base/'freeze.json')
manifest = base/'manifest.json'
assert sha(manifest.read_bytes()) == meta['digest']
assert meta['split'] == ['holdout']*2 + ['development']*10 + ['restart']*2
commit = meta['commit']
assert git('rev-parse', 'HEAD').decode().strip() == commit
cases = {sha(sha(t['File'].encode()).encode()): t for t in read(manifest)}
assert len(cases) == len({t['File'] for t in cases.values()}) == 14
hold, dev, fresh = [set(list(cases)[a:b]) for a,b in [(0,2),(2,12),(12,14)]]
journal, = (root/'store/runs').glob('*/journal.json')
j = read(journal)
active = read(root/'store/active/code-edit.json')
old, new = active['previousVersion'], active['version']
assert active['revision'] == 2 and j['stage'] == 'finished' and len(j['trials']) == 24
delivery = root/'delivery'/j['id']
receipt = read(delivery/'receipt.json')
assert receipt == dict(version=new, hash=sha((delivery/'harness.zip').read_bytes()), runId=j['id'])
backup = root.parent/'backups'/root.name/('2-'+j['id']+'.zip')
assert sha(backup.read_bytes()) == Path(str(backup)+'.sha256').read_text().strip()
outputs = {}
seen = set()


def check(key, score, candidate):
    t = cases[key]
    eid = score['evidenceId']
    assert eid not in seen and score['completed']
    seen.add(eid)
    e = score['executionEvidence']
    assert e['isolatedEdit'] and len(e['bills']) == e['trace']['requests'] <= 12
    assert all(x > 0 for x in e['bills']) and sum(e['bills']) == score['metrics']['usage']['tokens']
    assert {c['name'] for c in score['checks'] if c['passed']} >= {'source','json'}
    source = git('show', commit+':'+t['File'])
    assert source.decode() == t['Source']
    lines = source.decode().split('\n')
    i = t['Line']-1
    before = lines[i].rstrip('\r')
    lines[i] = t['ReviewLine'] + ('\r' if lines[i].endswith('\r') else '')
    patch = (root/'patches'/(eid+'.cs')).read_bytes()
    assert patch != source and patch == '\n'.join(lines).encode() and sha(patch) == t['ExpectedSha256']
    reference = read(root/'examples'/(key+'.json'))['example']['reference']
    assert json.loads(reference) == dict(file=t['File'], line=i+1, before=sha(source),
                                         after=sha(patch), removed=before, added=t['ReviewLine'])
    output = read(root/'executions'/(eid+'.json'))['output']
    assert (output == reference) == score['passed']
    if candidate:
        assert score['passed'] and e['trace']['projectedTool'] == 'stage_edit'
        assert key not in outputs
        outputs[key] = patch


feedback = {r['id']: r for r in map(read, (root/'feedback').glob('*.json'))}
assert set(feedback) == dev | fresh
for key, f in feedback.items():
    assert f['binding']['version'] == (new if key in fresh else old)
    check(key, f['score'], key in fresh)
print('live failures', sum(not feedback[k]['score']['passed'] for k in dev),
      'restart rejections', sum(feedback[k]['score']['executionEvidence']['rejectedEdits'] for k in fresh))
for stage, keys in [('development',dev), ('validation',hold)]:
    assert {x['id'] for x in j['plan'][stage+'Tasks']} == keys
    totals = []
    for version in [old,new]:
        rows = {t['taskId']:t['result'] for t in j['trials'] if t['version']==version and t['taskId'] in keys}
        assert set(rows) == keys
        for key, score in rows.items():
            check(key,score,version == new)
        totals.append([sum(s['passed'] for s in rows.values()),
                       sum(s['metrics']['elapsedSeconds'] for s in rows.values()),
                       sum(s['metrics']['usage']['tokens'] for s in rows.values())])
        if stage == 'development' and version == old:
            failures = {k:r['evidenceId'] for k,r in rows.items() if not r['passed']}
            for finding in read(delivery/'diagnosis.json')[0]['findings']:
                assert set(finding['taskIds']) <= failures.keys()
                assert set(finding['evidenceIds']) == {failures[k] for k in finding['taskIds']}
    a,b = totals
    print(stage, totals, 'time/token ratios', b[1]/a[1], b[2]/a[2])
    assert b[0]-a[0] >= (.05*len(keys) if stage=='development' else 0)
    assert b[1] <= 1.5*a[1] and b[2] <= 1.25*a[2]
assert outputs.keys() == cases.keys()
print('verified',len(seen),'executions,',len(outputs),'candidate files',receipt['hash'])
if sys.argv[2:] == ['--materialize']:
    target = base/'actual'
    assert not target.exists()
    git('clone','--local','--no-hardlinks','--no-checkout','.',str(target))
    git('-C',str(target),'checkout','--detach',commit)
    for key, data in outputs.items():
        path = target/cases[key]['File']
        assert path.resolve().is_relative_to(target) and not path.is_symlink()
        assert path.read_bytes().decode() == cases[key]['Source']
        path.write_bytes(data)
    git('-C',str(target),'-c','core.whitespace=cr-at-eol','diff','--check')
    (base/'review.patch').write_bytes(git('-C',str(target),'diff','--binary'))
