"""Verify the frozen project campaign from persisted records; never execute submitted code."""
import hashlib
import json
from pathlib import Path
import sys

if not __debug__:
    raise RuntimeError("Assertions required")


def read(path):
    return json.loads(path.read_bytes())


def sha(data):
    return hashlib.sha256(data if isinstance(data,bytes) else data.encode()).hexdigest().upper()


base=Path(sys.argv[1])
meta=read(base/'freeze.json')
assert sha((base/'manifest.json').read_bytes())==meta['digest']
projects=read(base/'manifest.json')
opened=all('OpenVerifier' in p for p in projects)
if opened:
    programs=[p['OpenVerifier']['Program'] for p in projects]
    assert len({p['RequestDigest'] for p in programs})==len(projects)
    assert all(0<p['Tokens'] and 0<=p['Seconds']<=420 for p in programs)
    print('author',sum(p['Tokens'] for p in programs),sum(p['Seconds'] for p in programs))
if meta.get('recovery'):
    assert sha((base/'recovery-training.json').read_bytes())==meta['recovery']
if meta.get('links'):
    assert sha((base/'links.json').read_bytes())==meta['links']
if opened or meta.get('structured'):
    assert sha((base/'tool-history.json').read_bytes())==meta['tools']
    prior=read(base/'tool-history.json')
    assert len(prior)>=3 and len({r['evidenceId'] for r in prior})==len(prior)
    steps=[c['toolId'] for c in prior[0]['executionEvidence']['trace']['calls']]
    assert all(r['passed'] and [c['toolId'] for c in r['executionEvidence']['trace']['calls']]==steps for r in prior)
if 'history' in meta or meta.get('synthesis') or meta.get('structured'):
    if 'history' in meta:
        assert sha((base/'history.json').read_bytes())==meta['history']
    assert all('Relation' not in x for p in projects for x in p['Examples']+p['Tests'])
    by_id={p['Id']:p for p in projects}
    decisions=read(base/'decisions.json')['Decisions']
    evidence={h['evaluation']['evidenceId'] for h in read(base/'history.json')} if 'history' in meta else set()
    for decision in decisions:
        p=by_id[decision['Project']]
        row=p['Examples'][decision['Seed']]
        assert decision['Witness']!=decision['Seed']
        assert row['Module']==decision['Module']==p['Examples'][decision['Witness']]['Module']
        assert not decision['EvidenceId'] or decision['EvidenceId'] in evidence
        row['Relation']=decision['Relation']
    assert projects==read(base/'inferred.json')
cases={sha(sha(p['Id'])):p for p in projects}
assert len(cases)==len(meta['split'])
groups={g:{k for k,s in zip(cases,meta['split']) if s==g} for g in set(meta['split'])}
contract,=(base/'.dougong-desktop/auto-harness/service').glob('*/contract.json')
root=contract.parent
runs=list(map(read,root.glob('store/runs/*/journal.json')))
active=read(root/'store/active/code-project.json')
if runs:
    parent,=[r for r in runs if not r['parentRun']]
    old=parent['result']['original']
    new=parent['result']['candidate'] or (parent['rounds'][0]['version'] if parent['rounds'] else None)
    print('revision',active['revision'],'primary outcome',parent['result']['reason'])
else:
    assert active['revision']==1
    old,new=active['version'],None
seen=set()
verified={}
probe_files={}


def derived_checks(task):
    """Recompute probes with independent business oracles, never using the submitted implementation."""
    if meta.get('graph'):
        if meta.get('dispatch'):
            from freeze_dispatch import specs,path,route
        else:
            from freeze_graph import specs,path
        i,=[i for i,t in enumerate(specs) if t[0]==task['Id']]
        signals=specs[i][2].split()
        relation,=[r['Relation'] for r in task['Examples'] if 'Relation' in r]
        assert relation.startswith('route-v1:')
        if meta.get('dispatch'):
            loops=[(a,b) for a in signals for b in signals if route(i,[a,b])[0]==route(i,[a])[0]]
        else:
            loops=[(signals[0],signals[0])]
        return [dict({k[0].lower()+k[1:]:v for k,v in check.items()},relation=relation)
                for first,loop in loops for n in [2,4] for exit_signal in signals
                for check in path(i,[first]+[loop]*n+[exit_signal])]
    result=[]
    def strings(x):
        if isinstance(x,str):
            yield x
        elif isinstance(x,(dict,list)):
            for item in (x.values() if isinstance(x,dict) else x):
                yield from strings(item)
    def rename(x):
        if isinstance(x,str):
            return x.replace(letter,symbol)
        if isinstance(x,list):
            return [rename(v) for v in x]
        if isinstance(x,dict):
            return {k:rename(v) for k,v in x.items()}
        return x
    for seed in task['Examples']:
        relation=seed.get('Relation')
        if not relation:
            continue
        x,y=seed['Input'],seed['Expected']
        variants=[]
        if relation.startswith('structured-v1:'):
            if meta.get('links'):
                from freeze_flow import oracle,texts,groups,table
            else:
                from freeze_structured import oracle,texts,groups,table
            from itertools import product
            key=task['Id']
            if key in texts:
                alphabet=''.join(texts[key][-1])
                args=[c+c+alphabet+c for c in alphabet]+[alphabet*2,alphabet[::-1]+alphabet]
            elif key in groups:
                field=groups[key][-3]
                args=[]
                for label in ['toString','constructor','valueOf','hasOwnProperty','keys','北京']:
                    item=dict(x[0],**{field:label})
                    args.append([item,x[0],item])
            else:
                rules=table(key)
                args=[dict(state=st,events=list(es)) for st in rules for es in product(rules[st],repeat=3)][:6]
            variants=[(arg,oracle(key,arg)) for arg in args]
        elif relation.startswith('flow-v1:'):
            from freeze_flow import oracle,render,texts,machines
            key=task['Id']
            source=seed['Via'][0]
            rows=[r for r in task['Examples'] if r['Module']==source and not r.get('Via')]
            args=[p['input'] for p in result if p['module']==source]+[r['Input'] for r in rows]
            if key in texts:
                args=[c+rows[0]['Input']+c for c in '𝄞𠮷🛰']+args
            args=[a for a in args if a!=x]
            pairs=[(a,render(key,oracle(key,a))) for a in args]
            if key in machines:
                pairs=[p for p in pairs if p[1]][:3]+[p for p in pairs if not p[1]][:3]
            variants=pairs[:6]
        elif relation.startswith('append-v1:'):
            from freeze_synthesis import oracle
            rows=[r['Input'] for r in task['Examples'] if r['Module']==seed['Module'] and not r.get('Via')]
            items=[b[-1] for a in rows for b in rows if b[:-1]==a]
            values=sorted(set(items[:len(items)*2//3]))
            for prefix in sorted(rows,key=len,reverse=True)[:2]:
                for value in [values[0],values[-1],values[len(values)//2]]:
                    arg=prefix+[value]
                    variants.append((arg,oracle(task['Id'],arg)))
        elif relation=='rename-symbol':
            letter=min(c for value in strings(x) for c in value if c.isascii() and c.isalpha())
            for symbol in '𝄞𠀀🧭':
                if not any(symbol in value for value in strings([x,y])):
                    variants.append((rename(x),rename(y)))
        elif relation=='permutation':
            variants=[(x[::-1],y),(x[1:]+x[:1],y)]
        else:
            assert relation=='idempotent'
            variants=[(x+x,y),([v for value in x for v in (value,value)],y)]
        for arg,expected in variants:
            probe=dict(module=seed['Module'],input=arg,expected=expected,relation=relation)
            if seed.get('Via'):
                probe['via']=seed['Via']
            if arg!=x and probe not in result:
                result.append(probe)
    return result


def verify(key, version, r):
    task=cases[key]
    eid=r['evidenceId']
    assert eid not in seen
    seen.add(eid)
    record=read(root/'executions'/(eid+'.json'))
    assert record['binding']['version']==version and record['score']==r
    evidence=r['executionEvidence']
    trace=evidence['trace']
    assert evidence['projectTask'] and len(evidence['bills'])==trace['requests']<=12
    assert sum(evidence['bills'])==r['metrics']['usage']['tokens'] and min(evidence['bills'])>0
    checks={c['name']:c['passed'] for c in r['checks']}
    if opened:
        assert evidence['openVerifier']
        derived=read(root/'boundaries'/(eid+'.json'))['generated']
        inputs=[t['input'] for t in derived]
        assert 3<=len(inputs)<=32 and all(x not in inputs[:i] for i,x in enumerate(inputs))
        assert all(t['Input'] not in inputs for t in task['Tests']+task['Examples'])
        assert all(t['relation'].startswith('differential-v1:') for t in derived)
    else:
        derived=derived_checks(task)
    assert len(derived)==(evidence.get('boundaryTotal') or 0)
    required={'source','behavior','json','reference'}
    if opened or meta.get('structured'):
        required.add('tool-path')
        tool=read(root/'tool-paths'/(eid+'.json'))
        assert tool['steps']==steps and tool['digest']==sha('ordered-v1/'+json.dumps(steps,separators=(',',':')))
        calls=trace['calls']
        rejected=evidence['rejectedEdits']
        assert tool['rejections']==rejected
        pathok=(checks['source'] and rejected in [0,1] and
                [c['toolId'] for c in calls]==steps+[steps[-1]]*rejected and
                len({c['invocationId'] for c in calls})==len(calls) and
                all(c['outcome']==0 and len(c['contentHash'])==64 for c in calls) and
                (not rejected or calls[-2]['contentHash']!=calls[-1]['contentHash']))
        assert tool['verified']==checks['tool-path']==pathok
    if meta.get('links'):
        required.add('tool-data')
        data=read(root/'tool-data'/(eid+'.json'))
        assert data['linked']==checks['tool-data']==checks['source']
        assert data['digest']==sha('links-v1/'+json.dumps([{k[0].upper()+k[1:]:v for k,v in link.items()} for link in data['links']],separators=(',',':')))
        assert {(x['from'],x['to'],x['sha256']) for x in data['links']}=={
            ('01.file','02.file',False),('01.content','02.before',True),
            ('02.source','03.source',False),('02.source','03.after',True)}
    if meta.get('recovery'):
        required.add('recovery')
        rec=read(root/'recovery'/(eid+'.json'))
        normal=sha('ordered-v1/'+json.dumps(steps,separators=(',',':')))
        retry=sha('ordered-v1/'+json.dumps(steps+[steps[-1]],separators=(',',':')))
        assert rec['digest']==sha('recovery-v1/'+normal+retry)
        decision=rec['decision']
        assert checks['recovery']==(decision['mayDeliver'] and decision['firstDivergence'] is None)
        assert checks['recovery']==(checks['tool-path'] and checks['reference'])
        if checks['recovery']:
            assert decision['stage']==('recovered' if rejected else 'direct')
    assert set(checks)==required | ({'boundary'} if derived else set())
    if derived:
        report=read(root/'boundaries'/(eid+'.json'))
        assert report['generated']==derived
        if meta.get('structured'):
            if meta.get('graph'):
                depth=4 if meta.get('dispatch') else 3
                assert len(derived) in ([32,48] if meta.get('dispatch') else [18]) and len(report['faults'])>=1
                if meta.get('dispatch'):
                    assert bool(report.get('draftDigest'))==(version==new)
                for fault in report['faults']:
                    i=fault['probe']
                    assert fault['origin']==derived[i]['module'] and fault['relation']==derived[i]['relation']
                    assert fault['affected']==[t['module'] for t in derived[i+1:i//depth*depth+depth]]
            assert len(report['decisions'])==(2 if meta.get('links') and not meta.get('graph') else 1)
            for choice in report['decisions']:
                ids={i for i,p in enumerate(derived) if p['relation']==choice['relation'] and (meta.get('graph') or p['module']==choice['module'])}
                assert choice['project']==task['Id'] and len(ids)==choice['generated']>0
                assert choice['initialFailures']==len(ids.intersection(report['discovered']))
        assert report['reviewBeforeSubmit']==(version==new)
        assert 0<=report['boundaryPassed']==evidence['boundaryPassed']<=len(derived)
        assert checks['boundary']==(checks['source'] and report['boundaryPassed']==len(derived))
        assert len(report['correctedAttempts'])<=evidence['rejectedEdits']*(len(derived) if opened else 1) and evidence['rejectedEdits']<=2
        assert len(report['discovered'])==len(set(report['discovered']))
        assert all(0<=i<len(derived) for i in report['discovered']+report['correctedAttempts'])
        if not report['reviewBeforeSubmit']:
            assert not report['correctedAttempts']
    assert r['passed']==(r['completed'] and all(checks.values()))
    assert sha(record['output'])==trace['outputHash']
    assert evidence['behaviorTotal']==len(task['Tests'])
    assert checks['behavior']==(checks['source'] and evidence['behaviorPassed']==len(task['Tests']))
    path=root/'projects'/(eid+'.json')
    assert path.exists()==checks['source']
    if checks['source']:
        files=read(path)
        assert files.keys()==task['Files'].keys() and all(files[n]!=task['Files'][n] for n in files)
        assert trace['calls'][0]['toolId']=='inspect_project' and trace['calls'][-1]['toolId']=='submit_project'
        assert checks['reference']==(trace['outputHash']==trace['calls'][-1]['contentHash'])
        if key in groups['holdout'] | groups['transfer']:
            probe_files[('original' if version==old else 'candidate',task['Id'])]=path.read_bytes()
        if checks['reference']:
            changes=[dict(file=n,before=sha(task['Files'][n]),after=sha(code),source=code) for n,code in files.items()]
            assert json.loads(record['output'])==dict(project=task['Id'],changes=changes)
    if version==new and r['passed']:
        verified[task['Id']]=path.read_bytes()
    return checks


live=list(map(read,root.glob('feedback/*.json')))
assert len(live)==10 and {r['id'] for r in live}==groups['development']
print('foreground behavior',sum(verify(r['id'],old,r['score'])['behavior'] for r in live),'complete',sum(r['score']['passed'] for r in live))
if not runs:
    assert sum(not r['score']['passed'] for r in live)<3
    print("no optimization required")
for run in runs:
    assert run['stage']=='finished' and run['result']['taskExecutions']==len(run['trials'])<=24
    assert run['tokens']<=3000000 and run['plan']['evaluatorId']==read(contract)['digest']
    if opened:
        assert run['tokens']+sum(p['Tokens'] for p in programs)+read(contract)['tokens']<=3000000
    print(run['id'],run['tokens'],run['result']['reason'])
    if run['parentRun']:
        assert run['parentRun']==parent['id'] and not run['rounds']
        assert run['result']['original']==old and run['result']['candidate']==new
        phases=[('transfer',groups['transfer'])]
    else:
        phases=[('development',groups['development']),('holdout',groups['holdout'])]
        failures={r['result']['evidenceId'] for r in run['trials'] if r['version']==old and
                  r['taskId'] in groups['development'] and not r['result']['passed']}
        decisions=read(root/'delivery'/run['id']/'diagnosis.json')
        assert all(set(d['evidenceIds'])<=failures for d in decisions)
    for name,keys in phases:
        rows=[t for t in run['trials'] if t['taskId'] in keys]
        if not rows:
            print(name,'not run')
            continue
        before={}
        totals=[]
        for ver in ([old,new] if new else [old]):
            data={r['taskId']:r['result'] for r in rows if r['version']==ver}
            assert set(data)==keys
            checks={k:verify(k,ver,r) for k,r in data.items()}
            if ver==old:
                before=checks
            if opened:
                total=sum(len(cases[k]['Tests']) for k in keys)
                print('private tests',sum(r['executionEvidence']['behaviorPassed'] or 0 for r in data.values()),'/',total)
                if run['result']['outcome']==1 and ver!=old and name=='development':
                    assert sum(c['behavior'] for c in checks.values())>sum(c['behavior'] for c in before.values())
            for k,cs in checks.items():
                lost=[c for c in cs if before[k][c] and not cs[c]]
                if lost:
                    print('regression',cases[k]['Id'],lost)
                    assert run['result']['outcome']!=1
            totals.append((sum(r['passed'] for r in data.values()),
                           sum(r['metrics']['elapsedSeconds'] for r in data.values()),
                           sum(r['metrics']['usage']['tokens'] for r in data.values())))
            print(name,ver['contentHash'][:8],'behavior',sum(c['behavior'] for c in checks.values()),
                  'full',sum(r['passed'] for r in data.values()),'of',len(data),
                  'seconds',round(sum(r['metrics']['elapsedSeconds'] for r in data.values()),2),
                  'tokens',sum(r['metrics']['usage']['tokens'] for r in data.values()))
        if len(totals)==2:
            a,b=totals
            print('time/token ratios',round(b[1]/a[1],4),round(b[2]/a[2],4))
            if run['result']['outcome']==1:
                assert b[0]-a[0]>=(0.05 if name=='development' else 0)*len(keys)
                assert b[1]<=1.5*a[1] and b[2]<=1.25*a[2]
                if name=='transfer':
                    assert b[0]==len(keys)
                    for k in keys:
                        pair=[t for t in rows if t['taskId']==k]
                        previous,updated=[next(t['result']['metrics'] for t in pair if t['version']==v) for v in [old,new]]
                        assert updated['elapsedSeconds']<=1.5*previous['elapsedSeconds']
                        assert updated['usage']['tokens']<=1.25*previous['usage']['tokens']
    assert len(seen)>=len(run['trials'])
assert len(seen)==10+sum(len(j['trials']) for j in runs)
if active['revision']==2:
    assert active['version']==new and active['previousVersion']==old
    delivery=root/'delivery'/parent['id']
    receipt=read(delivery/'receipt.json')
    assert receipt['version']==new and receipt['hash']==sha((delivery/'harness.zip').read_bytes())
    backup=root.parent/'backups'/root.name/('2-'+parent['id']+'.zip')
    assert sha(backup.read_bytes())==Path(str(backup)+'.sha256').read_text().strip()
    print('package',receipt['hash'])
print('checked',len(seen),'executions')
if sys.argv[2:]==['--export']:
    assert active['revision']==2 and len(runs)==2
    out=base/'review'
    out.mkdir(exist_ok=False)
    for name,content in verified.items():
        assert name.isascii() and name.replace('-','').isalnum()
        (out/(name+'.json')).write_bytes(content)
    (base/'verified-projects.json').write_text(json.dumps([c for c in cases.values() if c['Id'] in verified]))
    print('verified projects exported',len(verified))
    # Preserve both sets for independent checks, including rejected submissions, outside the verified folder.
    for (side,name),content in probe_files.items():
        assert name.isascii() and name.replace('-','').isalnum()
        folder=base/('probe-'+side)
        folder.mkdir(exist_ok=True)
        with (folder/(name+'.json')).open('xb') as dest:
            dest.write(content)
