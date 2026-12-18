"""Offline checks only. No candidate or prior submissions used for probe creation."""
from replay_omissions import read
from pathlib import Path
import sys,json,random
out=Path(sys.argv[1])
flow=bool(read(out/'freeze.json').get('links'))
if flow:
    from freeze_flow import texts,groups,table,oracle
else:
    from freeze_structured import texts,groups,table,oracle
rng=random.Random(25692 if flow else 127131)
review=[]
allchecks={}
for p in read(out/'manifest.json'):
    first,second=p['Files']
    key=p['Id']
    tests=[]
    known={json.dumps(t['Input'],sort_keys=True) for t in p['Examples']+p['Tests'] if t['Module']==first}
    while len(tests)<100:
        if key in texts:
            x=''.join(rng.choices(list(texts[key][-1]),k=rng.randrange(9,21)))
            render=len
        elif key in groups:
            k,v,op=groups[key][-3:]
            x=[{k:rng.choice(['warehouse','toString','constructor','hasOwnProperty','valueOf','北京','queue']),v:rng.randint(-100,100)} for _ in range(rng.randrange(4,17))]
            render=sorted
        else:
            rules=table(key)
            state=rng.choice(list(rules))
            x=dict(state=state,events=rng.choices(list(rules[state]),k=rng.randrange(9,18)))
            render=lambda s:s==list(rules)[-1]
        fingerprint=json.dumps(x,sort_keys=True)
        if fingerprint in known:continue
        known.add(fingerprint)
        tests.append(dict(Module=first,Input=x,Expected=oracle(key,x)))
    allchecks[key]=tests
    if flow and key in texts:
        tests=[dict(Module=first,Input=t['Input']+chr(0x1F400+i)+'e\u0301',
                    Expected=oracle(key,t['Input']+chr(0x1F400+i)+'e\u0301')) for i,t in enumerate(tests)]
    chained=[dict(Module=second,Via=[first],Input=t['Input'],Expected=render(t['Expected'])) for t in tests[:30]]
    review.append(dict(p,Tests=tests[:30]+chained))
for name,data in [('controls',allchecks),('extra',review)]:
    with (out/(name+'.json')).open('x') as f:json.dump(data,f)
