"""Public score audit. Optional local archive check, never dispatch a model."""
import hashlib, json, sys, tempfile, zipfile
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent/'evolve'))
from evolve.run import gate, totals, passed, read, require, sha
from tasks import tasks
from score_ablation import collect

history=Path('docs/auto-harness-history/study-41')
local=Path('artifacts/transfer41/session')

def net_digest(value):
    # System.Text.Json default encoder for these study receipts.
    text=json.dumps(value,ensure_ascii=False,separators=(',',':')).replace('\\"','\\u0022')
    for c in "<>&+'`":
        text=text.replace(c,'\\u%04X'%ord(c))
    text=''.join(c if ord(c)<127 else '\\u%04X'%ord(c) for c in text)
    return hashlib.sha256(text.encode('ascii')).hexdigest().upper()

def audit():
    result=read(history/'result.json')
    planners=result['planners']
    require(len(planners)==2,'Expected an actual revision')
    initial,revised=planners
    for planner in planners:
        require(net_digest(planner['policy'])==planner['digest'],'Policy digest')
    require(initial['policy']['Parent'] is None and revised['policy']['Parent']==initial['digest'] and
            initial['policy']['Advice']!=revised['policy']['Advice'],'Parent binding')
    evidence=read(history/'trials.json')
    seen=set()
    phases=['learn','feedback','held-0-0','held-1-0','held-0-1','held-1-1']
    require(list(evidence)==phases and len({t[0] for t in tasks})==16,'Cohort drift')
    prompts={}
    for phase,start,expected in zip(phases,[1,5,9,13,9,13],['c','cf']+['cfa']*4,strict=True):
        rows=evidence[phase]
        require(len(rows)==4,phase)
        for i,row in enumerate(rows,start):
            require(row['id']==f'issue-{i}' and (row['repo'],row['fix'])==tasks[i-1][:2],phase)
            arms=row['arms']
            require(set(arms)==set(expected),phase)
            prev=0
            for c in row['order']:
                r=arms[c]
                require(r['dispatch'] not in seen and prev<=r['start']<r['end'],row['id'])
                seen.add(r['dispatch'])
                prev=r['end']
                require(r['seconds']==(r['end']-r['start'])/1e9,phase)
                require((r['prompt']==r['source'])==(c=='c'),phase)
                require(r['lessons']==([] if c=='c' else (initial if c=='f' else revised)['policy']['Commits']),phase)
                require(r.get('interruption') or ('budget' in r and r['tokens']>0),phase)
                if passed(r):require(r['protectionReceipts']==2*r['protectedSites'],phase)
                key=(row['repo'],c)
                require(prompts.setdefault(key,r['prompt'])==r['prompt'],key)
            for field in ('source','schema','system','budget','rank'):
                require(len({str(r[field]) for r in arms.values() if field in r})<=1,field)
    require(len(seen)==60,'Dispatch count')
    learn=totals(evidence['learn'])
    feedback=totals(evidence['feedback'])
    require(result['learning']==learn and result['feedback']==feedback,'Training counts')
    require(initial['policy']['Commits']==[x['base'] for x in evidence['learn'] if passed(x['arms']['c'])],'Learning scope')
    require(any(not passed(x['arms']['f']) and 'tokens' in x['arms']['f'] for x in evidence['feedback']),'No feedback')
    require(set(revised['policy']['Commits'])<=set(initial['policy']['Commits'])|{x['base'] for x in evidence['feedback']},'Leak')
    groups=[evidence[k] for k in phases[2:]]
    require(result['rounds']==list(map(totals,groups)),'Round totals')
    train=[*learn.values(),*feedback.values()]
    learning=dict(complete=all(t['metered']==t['n'] for t in train),
        tokens=sum(t['tokens'] for t in train)+sum(t['usage']['Tokens'] for t in planners),
        seconds=sum(t['seconds'] for t in train)+sum(t['seconds'] for t in planners))
    require(result['verdict']==gate(groups,learning),'Verdict drift')
    print('Verified 60 repairs and 2 policy generations',result['verdict'])

def receipts():
    path=local.parent/'receipts.zip'
    receipt=read(history/'receipts.json')
    require(sha(path)==receipt['archive'],'Archive drift')
    with zipfile.ZipFile(path) as z, tempfile.TemporaryDirectory() as temp:
        require(z.testzip() is None and len(z.namelist())==receipt['files'],'Invalid archive')
        require(json.loads(z.read('result.json'))==read(history/'result.json'),'Result drift')
        sealed=json.loads(z.read('seal.json'))
        require(hashlib.sha256(z.read('seal.json')).hexdigest()==read(history/'result.json')['seal'],'Seal drift')
        for name,digest in sealed['files'].items():
            matches=[k for k in z.namelist() if name.endswith('/'+k.removeprefix('code/'))]
            require(len(matches)==1 and hashlib.sha256(z.read(matches[0])).hexdigest()==digest,name)
        seen=set()
        for k in z.namelist():
            if k.startswith(('learn/','feedback/','held-')) and k.endswith(('.json','.start','.diff')):
                z.extract(k,temp)
        for stage in ('initial','revision'):
            output=json.loads(z.read(stage+'-output.json'))
            inputs=json.loads(z.read(stage+'-input.json'))
            previous=inputs['parent']
            require(output==read(history/'result.json')['planners'][int(stage=='revision')],stage)
            require(output['input']==hashlib.sha256(z.read(stage+'-input.json')).hexdigest(),'Input drift')
            require(output['policy']['EvidenceHash']==net_digest(dict(prior=output['policy']['Parent'],
                previous=previous and previous['Advice'],observations=inputs['observations'])),'Observation drift')
        for phase,rows in read(history/'trials.json').items():
            raw=json.loads(z.read(phase+'.json'))
            for row in raw:
                for c,r in row['arms'].items():
                    r.pop('observedEdits',None)
                    label={'a':'adaptive','c':'cold','f':'frozen'}[c]
                    folder=Path(temp)/phase/row['id']/label
                    batch=folder/'batch.json'
                    policy=read(batch)['Policy']
                    require(policy==(None if c=='c' else read(history/'result.json')['planners'][int(c=='a')]['policy']),phase)
                    actual=collect(folder,batch,row['id'],'cold' if c=='c' else 'strategy',r['lessons'],seen,set())
                    require(r==actual,(phase,row['id'],c))
            require(raw==rows,phase)
    print('Local evidence verified')

if __name__=='__main__':
    audit()
    if '--receipts' in sys.argv:receipts()
