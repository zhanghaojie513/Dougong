"""Post-hoc differential stress test of accepted transfer patches. Never feeds selection."""
import sys,itertools
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent/'autopatch'))
import run as h

def response(path):
    value=h.read(path)['response']['text'].strip()
    if value.startswith('```') and value.endswith('```'):
        value=value.partition('\n')[2][:-3].strip()
    return value

def variants(args):
    pool={}
    for values in args:
        for val in values:
            for item in [val,[val],dict(x=val)]+([float(val)] if type(val)==int else []):
                pool[h.encode(item)]=item
    for values in itertools.islice(itertools.product(pool.values(),repeat=len(args[0])),256):
        if not any(h.encode(values)==h.encode(a) for a in args):yield values

def challenge(task,program,target):
    tree,ref=h.materialize(task)
    for site in ref['ranked'][:4]:
        if site['path']!=task[2]:continue
        bodies=([program['body']] if isinstance(program,dict)
                else h.transform(program,h.extract(tree,site),ref['public']))
        for body in bodies:
            try:code=h.apply(tree,site,body)
            except (ValueError,SyntaxError,TypeError):continue
            if h.sha(h.encode([site['path'],code]))!=target:continue
            good=h.git(h.repo(task[0]),'show',task[1]+':'+task[2]).decode()
            args=list(variants(task[7]))
            a,b=h.sandbox('probe.py',[(s,task[3],args,task[2]) for s in (good,code)])
            valid=[(x,y[0],z[0]) for x,y,z in zip(args,a,b,strict=True) if y[0] and y[0][0]=='value']
            errors=[v for v in valid if h.encode(v[1])!=h.encode(v[2])]
            return dict(repo=task[0],patch=target,valid=len(valid),errors=len(errors),example=errors[:1],
                        survives=bool(valid) and not errors)
    raise ValueError('Missing patch')

if __name__=='__main__':
    result=h.read(h.root/'abstract/report.json')
    confirm=h.read(h.root/'confirmation/report.json')
    extra=h.read(Path(__file__).with_name('confirmation.json'))
    for k,rows in result['held'].items():
        op=response(h.root/f'abstract/learn-{k}.json')
        h.require(h.sha(op.encode())==result['waves'][int(k)//5-1]['operator'],'operator drift')
        for row in rows:
            if row['passed']:print(h.json.dumps(challenge(h.tasks[row['index']],op,row['patch'])))
        for row in confirm['rows']:
            if row['origin']==int(k)-1 and row['marks']['bank3']:
                task=extra[row['index']-33]
                print(h.json.dumps(challenge(task,op,row['choices']['bank3'])))
                if row['marks']['direct']:
                    path=h.root/'confirmation'/(row['bills'][0]['key']+'.json')
                    d=h.json.loads(response(path))
                    print(h.json.dumps(challenge(task,d,row['choices']['direct'])))
