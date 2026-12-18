"""Independent domain functions check derived labels. No model or SDK code runs here."""
from pathlib import Path
import json
import sys
if not __debug__: raise RuntimeError('Assertions required')
root=Path(sys.argv[1])
def load(name): return json.loads((root/name).read_bytes())
tasks={p['Id']:p for p in load('manifest.json')}
def insert(x,pos,items):
    result=list(x)
    result[pos:pos]=items
    return result

def unique_abs(xs):
    seen=[]
    for item in xs:
        n=abs(item)
        if n not in seen: seen.append(n)
    return seen

functions={
 'filter-log':lambda x:[s for s in x if s!='!'],
 'checkpoints':lambda x:[''.join(list(x)[:i]) for i in range(len(x)+1)],
 'insert-flag':lambda x:insert(x,1,'*'),
 'delete-token':lambda x:[s for i,s in enumerate(x) if i!=1],
 'double-tag':lambda x:insert(x,2,'[]'),
 'mask-head':lambda x:['*' if i==0 else s for i,s in enumerate(x)],
 'offset-map':lambda x:[len(x),[[i,x[i]] for i in range(len(x))]],
 'binding':lambda x:[list(v) for v in zip(x,[1,2,3])],
 'checksum-text':lambda x:''.join('|'+s for s in x[::-1]),
 'separator-position':lambda x:next((i for i,c in enumerate(x) if c=='!'),-1),
 'last-break':lambda x:max([i for i,c in enumerate(x) if c=='!'],default=-1),
 'quoted-items':lambda x:['(%s)'%s for s in x],
 'ledger-total':lambda x:sum(n for n in x if isinstance(n,int)),
 'inventory-keys':unique_abs
}
verified={}
for decision in load('decisions.json')['Decisions']:
    task=tasks[decision['Project']]
    first=next(iter(task['Files']))
    assert first==decision['Module']
    path=root/'.dougong-desktop/auto-harness/service'
    runs=[json.loads(f.read_bytes()) for f in path.glob('*/boundaries/*.json')]
    rows=[r for r in runs if r['generated'][0]['module']==first]
    assert rows,task['Id']
    for row in rows:
        assert len(row['generated'])==decision['Generated']
        assert len(row['discovered'])==decision['InitialFailures']
        for check in row['generated']:
            assert check['relation']==decision['Relation']
            arg=check['input']
            assert not any(test['Input']==arg for test in task['Examples']+task['Tests'] if test['Module']==first)
            assert functions[task['Id']](arg)==check['expected']
            verified[(task['Id'],json.dumps(arg))]=True
assert len(verified)==sum(d['Generated'] for d in load('decisions.json')['Decisions'])==40
print('40/40 distinct inferred expectations matched independent domain functions.')
