"""Freeze two prior accepted submissions as new diagnostic inputs. No training or overwrites."""
from pathlib import Path
import hashlib,json,sys
def read(p):return json.loads(p.read_bytes())
def sha(x):return hashlib.sha256(x if isinstance(x,bytes) else x.encode()).hexdigest().upper()
def history(b):
    d,=b.glob('.dougong-desktop/auto-harness/service/*/contract.json')
    root=d.parent
    rows=[]
    for file in sorted(root.glob('feedback/*.json')):
        f=read(file)
        s=f['score']
        if not s['passed']:continue
        x=read(root/'executions'/file.name)
        assert s==x['score'] and not read(root/'examples'/(f['id']+'.json'))['reserved']
        assert file.stem==s['evidenceId'] and sha(x['output'])==s['executionEvidence']['trace']['outputHash']
        s['feedback']=''
        rows.append(s)
    assert len(rows)>=3
    return rows

def freeze(out,cases,split,prior,**info):
    out.mkdir(exist_ok=False,parents=True)
    (out/'manifest.json').write_text(json.dumps(cases,ensure_ascii=False,indent=2))
    (out/'tool-history.json').write_text(json.dumps(history(prior)))
    meta=dict(info,digest=sha((out/'manifest.json').read_bytes()),tools=sha((out/'tool-history.json').read_bytes()),split=split,structured=True)
    (out/'freeze.json').write_text(json.dumps(meta))
    print(meta['digest'])

if __name__=='__main__':
    assert __debug__
    b,out=map(Path,sys.argv[1:])
    assert sha((b/'manifest.json').read_bytes())==read(b/'freeze.json')['digest']
    d,=b.glob('.dougong-desktop/auto-harness/service/*/contract.json')
    root=d.parent
    j,=[r for r in map(read,root.glob('store/runs/*/journal.json')) if not r['parentRun']]
    cases=[]; ids={}
    for p in read(b/'manifest.json'):
        if p['Id'] not in ['job-queue','resource-sampling']:continue
        row,=[t for t in j['trials'] if t['version']==j['result']['candidate'] and t['taskId']==sha(sha(p['Id']))]
        r=row['result']
        assert r['passed'] and all(c['passed'] for c in r['checks'])
        eid=r['evidenceId']
        record=read(root/'executions'/(eid+'.json'))
        assert record['score']==r and sha(record['output'])==r['executionEvidence']['trace']['calls'][-1]['contentHash']
        submitted=read(root/'projects'/(eid+'.json'))
        assert submitted==read(b/'review'/(p['Id']+'.json'))
        assert json.loads(record['output'])['changes']==[dict(file=f,before=sha(p['Files'][f]),after=sha(v),source=v) for f,v in submitted.items()]
        ids[p['Id']]=eid
        p['Files']=submitted
        # Public confirmations use ordinary names. No colliding names or hidden labels are supplied.
        for label,vs in [('north',[11,34]),('south',[87,12]),('central',[9,22,8])]:
            if p['Id']=='job-queue':
                probe=dict(Module='buckets.js',Input=[dict(queue=label,id=str(v)) for v in vs],Expected={label:list(map(str,vs))})
            else:
                probe=dict(Module='peaks.js',Input=[dict(worker=label,cpu=v) for v in vs],Expected={label:max(vs)})
            p['Examples'].append(probe)
        cases.append(p)
    freeze(out,cases,['diagnostic']*2,b.parent/'projects-04',priorIds=ids)
