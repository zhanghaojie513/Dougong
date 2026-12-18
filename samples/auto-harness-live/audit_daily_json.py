"""Read-only audit of desktop daily JSON campaign. Uses frozen inputs and IPC history, no model."""
import hashlib
import json
from pathlib import Path
import sys
import zipfile


def read(p):
    return json.loads(p.read_text())


def sha(data):
    return hashlib.sha256(data if isinstance(data, bytes) else data.encode()).hexdigest().upper()


def unique(pairs):
    assert len(dict(pairs)) == len(pairs)
    return dict(pairs)


def audit(base, drill):
    profile = base/'.dougong-desktop'
    root = profile/'auto-harness'
    contract, = root.glob('service/*/contract.json')
    service = contract.parent
    assert not (profile/'provider-config.json').is_symlink()
    assert sha((base/'frozen.json').read_bytes()) == '5197A9520BB7B3A148EB1292AFFBF2BA2DFFDCB2FEE3AFF5706C03371B1C3EE2'
    prompts = read(base/'frozen.json')
    rows = [json.loads(line) for line in (base/'index.jsonl').read_text().splitlines()]
    assert [r['i'] for r in rows] == list(range(22)) and len(set(r['sid'] for r in rows)) == 22
    ids, expected, files = [], {}, set()
    feedback = {x['id']:x for x in map(read,service.glob('feedback/*.json'))}
    assert len(feedback) == 20
    foreground = []
    for i,record in enumerate(rows):
        values = prompts[i].splitlines()[1:]
        ref = unique([v.split('=',1) for v in values]) if i%2 else values
        files.update(ref.values() if i%2 else ref)
        uid = sha(sha('\n'.join(sorted(values))))
        ids.append(uid)
        expected[uid] = ref
        task = read(service/'examples'/(uid+'.json'))
        assert task['reserved']==(i<2) and task['example']['prompt']==prompts[i]
        assert json.loads(task['example']['reference']) == ref
        obs = read(root/'observations'/(record['id']+'.json'))
        assert obs['sessionId']==sha(record['sid']) and obs['enumerationCompleted']
        for m in obs['modelRequests']:
            total = m['inputTokens']+m['outputTokens']+(m['cacheReadTokens'] or 0)+(m['cacheCreationTokens'] or 0)
            assert m['streamCompleted'] and m['totalTokens']==total>0
            foreground.append(total)
        if i<2:
            assert uid not in feedback
            continue
        f=feedback[uid]
        assert f['score']['completed'] and f['binding']['activationRevision']==(1 if i<12 else 2)
        assert sum(m['totalTokens'] for m in obs['modelRequests'])==f['score']['metrics']['usage']['tokens']
        if i>=12:
            assert f['score']['passed'] and obs['daily']['verdict']=='verified'
            history=(profile/'sessions'/(record['sid']+'.jsonl')).read_text().splitlines()
            reply,=[r['Payload']['text'] for line in history if line.startswith('{') and (r:=json.loads(line))['Kind']=='ModelResponse']
            assert json.loads(reply,object_pairs_hook=unique)==ref
    assert len(files)==132 and len(foreground)==21
    path,=service.glob('store/runs/*/journal.json')
    j=read(path)
    a=read(service/'store/active/daily-json.json')
    assert j['stage']=='finished' and len(j['trials'])==24 and a['revision']==2
    assert a['version']==j['result']['candidate'] and a['previousVersion']==j['result']['original']
    gates=j['plan']['gates']
    assert (gates['minimumDevelopmentQualityGain'],gates['maximumDurationRatio'],gates['maximumTokenRatio'])==(.05,1.5,1.25)
    delivery=service/'delivery'/j['id']
    diagnosis,=read(delivery/'diagnosis.json')
    eligible=set()
    total=diagnosis['usage']['tokens']
    for phase,group in [('development',ids[2:12]),('validation',ids[:2])]:
        assert set(group)=={t['id'] for t in j['plan'][phase+'Tasks']}
        pairs=[]
        for side in ('original','candidate'):
            trials=[t for t in j['trials'] if t['version']==j['result'][side] and t['taskId'] in group]
            assert sorted(t['taskId'] for t in trials)==sorted(group)
            passed=set()
            seconds=tokens=0
            for t in trials:
                execution=read(service/'executions'/(t['id']+'.json'))
                r=t['result']
                assert r['completed'] and r==execution['score']
                try:
                    ok=json.loads(execution['output'],object_pairs_hook=unique)==expected[t['taskId']]
                except ValueError:
                    ok=False
                assert ok==r['passed']
                if ok: passed.add(t['taskId'])
                if phase=='development' and side=='original' and r['executionEvidence']['verifiedJsonFence']:
                    assert not ok and json.loads('\n'.join(execution['output'].strip().splitlines()[1:-1]))==expected[t['taskId']]
                    eligible.add(r['evidenceId'])
                m=r['metrics']
                assert sum(r['executionEvidence']['bills'])==m['usage']['tokens']>0
                seconds+=m['elapsedSeconds']
                tokens+=m['usage']['tokens']
            total+=tokens
            pairs.append((passed,seconds,tokens))
        old,new=pairs
        assert old[0]<=new[0] and len(new[0])-len(old[0])>=(.05*len(group) if phase=='development' else 0)
        assert 0<new[1]<=old[1]*1.5 and 0<new[2]<=old[2]*1.25
        print(phase, len(old[0]),len(new[0]),'seconds %.3fx tokens %.3fx'%(new[1]/old[1],new[2]/old[2]))
    assert total==j['tokens'] and total+read(contract)['tokens']<=3000000
    assert diagnosis['evidenceIds'] and set(diagnosis['evidenceIds'])<=eligible
    receipt=read(delivery/'receipt.json')
    assert receipt['version']==a['version'] and receipt['hash']==sha((delivery/'harness.zip').read_bytes())
    backup=service.parent/'backups'/service.name/('2-'+j['id']+'.zip')
    assert sha(backup.read_bytes())==Path(str(backup)+'.sha256').read_text()
    with zipfile.ZipFile(backup) as z:
        assert z.testzip() is None and json.loads(z.read('store/active/daily-json.json'))==a
    restored=read(drill/'store/active/daily-json.json')
    assert restored['revision']==3 and restored['version']==a['previousVersion'] and restored['previousVersion']==a['version']
    print('PASS',j['id'],'campaign tokens',total,'foreground incl. calibration',sum(foreground),'restart 10/10, restored rollback 3')


if __name__=='__main__':
    if not __debug__: raise RuntimeError('Assertions required')
    audit(Path(sys.argv[1]),Path(sys.argv[2]))
