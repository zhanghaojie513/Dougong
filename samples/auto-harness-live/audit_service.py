"""Regrade the real changelog campaign from Git objects and archived answers. No provider calls."""
import hashlib
import json
import re
import subprocess
import sys
import zipfile
from pathlib import Path

if not __debug__:
    raise RuntimeError('Assertions must be enabled')
root = Path(sys.argv[1])
drill = Path(sys.argv[2])
def read(path):
    return json.loads(path.read_bytes())
def digest(raw):
    return hashlib.sha256(raw).hexdigest().upper()
def expected(prompt):
    answer = dict(Added=[], Fixed=[], Changed=[])
    lines = prompt.splitlines()[1:]
    assert len(lines) == 5
    for line in lines:
        sha, subject = line.split('\t', 1)
        assert re.fullmatch('[0-9a-f]{40}', sha)
        assert subprocess.check_output(['git','show','-s','--format=%s',sha]).decode().rstrip('\n') == subject
        prefix = re.split('[:(]', subject)[0]
        answer[{'feat':'Added','fix':'Fixed'}.get(prefix,'Changed')].append(sha[:7])
    return answer

journal, = root.glob('store/runs/*/journal.json')
run = read(journal)
result = run['result']
plan = run['plan']
assert run['stage']=='finished' and result['outcome']==1
assert plan['maximumTaskExecutions']==result['taskExecutions']==len(run['trials'])==24
assert plan['maximumRounds']==plan['repeats']==1
contract = read(root/'contract.json')
assert contract['digest']==plan['evaluatorId']
assert plan['maximumCampaignTokens'] + contract['tokens'] == 3000000
assert plan['timeout']=='01:00:00'
g=plan['gates']
assert (g['minimumDevelopmentQualityGain'],g['maximumDurationRatio'],g['maximumTokenRatio'])==(.05,1.5,1.25)
dev,hold = [{t['id'] for t in plan[key]} for key in ('developmentTasks','validationTasks')]
assert not dev & hold and len(dev)==10 and len(hold)==2 and hold==set(plan['validationEvidenceIds'])
rows = {}
history=(root/'history.txt').read_text().splitlines()
assert len({line[:40] for line in history})==60
for item in plan['developmentTasks']+plan['validationTasks']:
    key=item['id']
    saved=read(root/'examples'/f'{key}.json')
    assert saved['reserved']==(key in hold)
    assert item['prompt']==saved['example']['prompt']
    lines=item['prompt'].splitlines()[1:]
    assert lines==history[history.index(lines[0]):history.index(lines[0])+5]
    assert (lines[0] in history[:10])==(key in hold)
    assert digest(lines[0][:40].encode())==key
    rows[key]=expected(item['prompt'])
    assert rows[key]==json.loads(saved['example']['reference'])
live=[read(p) for p in root.glob('feedback/*.json')]
assert {x['id'] for x in live}==dev and sum(not x['score']['passed'] for x in live)>=3
delivery=root/'delivery'/run['id']
diagnosis,=read(delivery/'diagnosis.json')
assert diagnosis['evidenceIds'] and set(diagnosis['evidenceIds']) <= {t['id'] for t in run['trials'][:10] if not t['result']['passed']}
cost=diagnosis['usage']['tokens']
arms={'original':{},'candidate':{}}
for t in run['trials']:
    key=t['taskId']
    arm='original' if t['version']==result['original'] else 'candidate'
    assert t['version']==result[arm] and key not in arms[arm]
    proof=read(root/'executions'/(t['id']+'.json'))
    row=t['result']
    assert proof['score']==row and proof['binding']['version']==t['version']
    evidence=row['executionEvidence']
    assert digest(proof['output'].encode())==evidence['trace']['outputHash']
    try:
        passed=json.loads(proof['output'])==rows[key]
    except ValueError:
        passed=False
    assert row['completed'] and not evidence['truncated'] and row['passed']==passed==all(c['passed'] for c in row['checks'])
    assert row['metrics']['quality']==int(passed) and row['metrics']['elapsedSeconds']<=420
    assert 0<len(evidence['bills'])==evidence['trace']['requests']<=12
    assert sum(evidence['bills'])==row['metrics']['usage']['tokens']
    cost+=sum(evidence['bills'])
    arms[arm][key]=row
assert cost==run['tokens']==result['knownTokens']<=plan['maximumCampaignTokens']
summary={}
for name,ids in [('development',dev),('holdout',hold)]:
    def totals(arm):
        a=arms[arm]
        return dict(passed=sum(a[i]['passed'] for i in ids),seconds=sum(a[i]['metrics']['elapsedSeconds'] for i in ids),
                    tokens=sum(a[i]['metrics']['usage']['tokens'] for i in ids))
    old,new=totals('original'),totals('candidate')
    assert new['passed']-old['passed']>=len(ids)*(.05 if name=='development' else 0)
    assert new['seconds']<=1.5*old['seconds'] and new['tokens']<=1.25*old['tokens']
    for i in ids:
        def checks(a):
            return {c['name'] for c in arms[a][i]['checks'] if c['passed']}
        assert checks('original')<=checks('candidate')
    summary[name]=[old,new]
active=read(root/'store/active/changelog.json')
assert active['revision']==2 and active['version']==result['candidate']
package=delivery/'harness.zip'
assert digest(package.read_bytes())==read(delivery/'receipt.json')['hash']
with zipfile.ZipFile(package) as archive:
    assert digest(archive.read('bundle.json'))==active['version']['contentHash']
    assert json.loads(archive.read('evaluation.json'))==result
rolled=read(drill/'store/active/changelog.json')
assert rolled['revision']==3 and rolled['version']==result['original']
window=read(drill/'store/monitor/changelog/samples-2.json')
assert [r['passed'] for r in window]==[True]*7+[False]*3
for r in window:
    assert r['binding']['version']==active['version']
    data=read(drill/'executions'/(r['evidenceId']+'.json'))
    assert data['score']['executionEvidence']['truncated']==(not r['passed'])
    if r['passed']:
        task=read(drill/'examples'/(r['id']+'.json'))['example']
        assert json.loads(data['output'])==expected(task['prompt'])
print(json.dumps(dict(run=run['id'],groups=summary,campaignTokens=cost,rubricTokens=contract['tokens'],
                      package=digest(package.read_bytes()),revision=2,drillRevision=3),indent=2))
