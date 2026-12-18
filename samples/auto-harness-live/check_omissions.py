"""Recheck real accepted project artifacts and model repairs against both old and new criteria."""
import json,difflib
from pathlib import Path
import sys
from replay_omissions import read,sha
assert __debug__
old,base=map(Path,sys.argv[1:])
meta=read(base/'freeze.json')
assert meta['digest']==sha((base/'manifest.json').read_bytes())
assert meta['tools']==sha((base/'tool-history.json').read_bytes())
assert meta['priorIds'].keys()=={'resource-sampling','job-queue'}
original=[p for p in read(old/'manifest.json') if p['Id'] in meta['priorIds']]
enhanced=read(base/'inferred.json')
d,=base.glob('.dougong-desktop/auto-harness/service/*/contract.json')
root=d.parent
out=base/'after'
out.mkdir(exist_ok=True)
for p in enhanced:
    key=p['Id']
    prior,=[x for x in original if x['Id']==key]
    accepted=read(old/'review'/(key+'.json'))
    assert p['Files']==accepted and p['Tests']==prior['Tests']
    p['Files']=prior['Files']
    f,=[f for f in map(read,root.glob('feedback/*.json')) if f['id']==sha(sha(key))]
    s=f['score'];eid=s['evidenceId']
    record=read(root/'executions'/(eid+'.json'))
    assert record['score']==s
    trace=s['executionEvidence']['trace']
    report=read(root/'boundaries'/(eid+'.json'))
    assert len(report['generated'])==report['boundaryPassed']==6 and len(report['discovered'])==4
    assert read(root/'tool-paths'/(eid+'.json'))['verified']
    assert all(c['passed'] for c in s['checks'] if c['name']!='reference')
    for t in report['generated']:
        expected={}
        for item in t['input']:
            if key=='job-queue':expected.setdefault(item['queue'],[]).append(item['id'])
            else:expected[item['worker']]=max(item['cpu'],expected.get(item['worker'],item['cpu']))
        assert expected==t['expected']
    file=root/'projects'/(eid+'.json')
    (out/(key+'.json')).write_bytes(file.read_bytes())
    patch=[]
    for name,code in read(file).items():
        patch.extend(difflib.unified_diff((accepted[name]+'\n').splitlines(True),(code+'\n').splitlines(True),'a/'+name,'b/'+name))
    (out/(key+'.patch')).write_text(''.join(patch))
    assert sha(record['output'])==trace['outputHash'] and s['passed']==(trace['outputHash']==trace['calls'][-1]['contentHash'])
    print(key,meta['priorIds'][key],eid,report['discovered'],s['passed'],s['metrics'])
(base/'prior.json').write_text(json.dumps(original))
(base/'counterfactual.json').write_text(json.dumps(enhanced))
