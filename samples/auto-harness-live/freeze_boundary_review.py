"""Additional, offline transfer diagnostics. Never feed results into training or promotion."""
import hashlib
import json
from pathlib import Path
import random
import sys

root=Path(sys.argv[1])
manifest=(root/'manifest.json').read_bytes()
freeze=json.loads((root/'freeze.json').read_bytes())
if hashlib.sha256(manifest).hexdigest().upper()!=freeze['digest']:
    raise ValueError('manifest mismatch')
cases=[p for p,phase in zip(json.loads(manifest),freeze['split']) if phase=='transfer']
if [p['Id'] for p in cases]!=['range-summary','catalogue-dedupe']:
    raise ValueError('unexpected projects')
rng=random.Random(20261217)
for p in cases:
    a,b=p['Files']
    rows=[]
    seen=set()
    def key(t):
        return (t['Module'],tuple(t.get('Via',[])),json.dumps(t['Input'],sort_keys=True))
    seen.update(key(t) for t in p['Tests']+p['Examples'])
    for i in range(20):
        x=[rng.randint(-9000,9000) for _ in range(5+i)]
        x.extend(x[1:4])
        rng.shuffle(x)
        if p['Id']=='range-summary':
            x[2:4]=[str(100000+i),None]
            x[-1]=i+0.375
            numbers=[v for v in x if type(v) in (int,float)]
            y=[min(numbers),max(numbers)]
            z=y[1]-y[0]
        else:
            y=list(dict.fromkeys(x))
            z={str(v):k for k,v in enumerate(y,1)}
        for test in [dict(Module=a,Input=x,Expected=y),dict(Module=b,Input=y,Expected=z),
                     dict(Module=b,Via=[a],Input=x,Expected=z)]:
            if key(test) in seen:
                raise ValueError('overlap')
            seen.add(key(test))
            rows.append(test)
    p['Tests']=rows
data=json.dumps(cases,ensure_ascii=False).encode()
with (root/'transfer-review.json').open('xb') as file:
    file.write(data)
digest=hashlib.sha256(data).hexdigest().upper()
with (root/'transfer-review.sha256').open('x') as file:
    file.write(digest)
print(digest)
