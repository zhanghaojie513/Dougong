"""Post-study veto only. Never sends a request or modifies a candidate."""
import sys,random,collections,concurrent.futures
from pathlib import Path
base=Path(__file__).resolve().parent
sys.path.insert(0,str(base/'counterexample'))
import study as s
from fixtures44 import *
docs=base.parents[1]/'docs/auto-harness-history/study-44'
report=read(docs/'report.json')
first=read(root/'study/seal.json')['refs']
second=read(root/'sdk/seal.json')['cases']

def novel(i):
    used=set(map(encode,first[i]['inputs']))
    for probes in second.get(str(i),{}).values():
        if isinstance(probes,list):used.update(p['Input'].encode() for p in probes)
    rng=random.Random(i)
    seen=[]
    for _ in range(5000):
        x=rng.choice(s.tasks[i]['public'])
        for j in range(3):x=rng.choice(list(mutations(x)))
        if encode(x) in used:continue
        used.add(encode(x))
        seen.append(x)
        if len(seen)==128:return seen
    raise ValueError(i)

def replay(i):
    t=s.tasks[i]
    xs=novel(i)
    a,b=sources(t)
    old,new=[sandbox(source=src,inputs=xs,call=t['call']) for src in (a,b)]
    check(old and new,'reference')
    controls=sum(encode(x)==encode(y) for x,y in zip(old,new,strict=True))
    results={}
    def score(key,path,expected):
        if expected not in results:
            raw=read(path)['response']['text'].strip()
            if raw.startswith('```') and raw.endswith('```'):raw=raw.partition('\n')[2][:-3].strip()
            patch=sandbox(program=raw,context=dict(source=a))
            check(patch and sha(patch.encode())==expected,key)
            actual=sandbox(source=patch,inputs=xs,call=t['call'])
            check(actual,key)
            errors=s.compare(dict(old=old,new=new),actual,range(len(xs)))
            results[expected]=dict(keys=[],errors=dict(collections.Counter(errors.values())),
                                   witness=next((xs[j] for j in errors),None))
        results[expected]['keys'].append(key)
    for r in report['study']['train']+sum(report['study']['rounds'],[]):
        if r['index']!=i:continue
        for arm,passed in r['marks'].items():
            if passed:
                k=r['choices'][arm]
                score(f"{r['rep']}-{arm}",root/'study'/(r['bills'][k]['key']+'.json'),r['attempts'][k]['patch'])
    for r in report['sdk']['rows']:
        if r['index']==i and r['passed']:
            path=root/'sdk'/(r['bills'][-1]['key']+'.json') if r['bills'] else root/'study'/f'0-{i:02}-initial.json'
            score('sdk-'+r['arm'],path,r['patches'][-1])
    return dict(index=i,repo=t['repo'],inputs=sha(encode(xs)),count=len(xs),controls=controls,results=results)

if __name__=='__main__':
    with concurrent.futures.ThreadPoolExecutor(3) as pool:
        rows=list(pool.map(replay,range(len(s.tasks))))
    path=docs/'stress.json'
    if sys.argv[1:]==['--record']:
        with path.open('x') as f:json.dump(rows,f,indent=2,sort_keys=True)
    check(read(path)==rows,'stress drift')
    print('unique patches',sum(len(r['results']) for r in rows))
    for r in rows:
        for v in r['results'].values():
            if v['errors']:print(r['repo'],v)
