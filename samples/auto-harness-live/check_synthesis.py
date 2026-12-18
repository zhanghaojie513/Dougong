"""Generate separate, reproducible control pairs for the compiled verifier, not training."""
import random
from freeze_synthesis import oracle
from pathlib import Path
import json
import sys

root=Path(sys.argv[1])
rng=random.Random(417291)
data={}
review=[]
for p in json.loads((root/'manifest.json').read_bytes()):
    key=p['Id']
    first,second=p['Files']
    controls=[]
    tests=[]
    known={tuple(t['Input']) for t in p['Examples']+p['Tests'] if t['Module']==first}
    while len(controls)<200:
        x=[rng.randint(-9,9) for _ in range(rng.randint(1,10))]
        y=x+[rng.randint(-10,10)]
        if tuple(x) in known or tuple(y) in known: continue
        known.update([tuple(x),tuple(y)])
        for arg in (x,y):
            v=oracle(key,arg)
            controls.append(dict(Module=first,Input=arg,Expected=v))
        if len(tests)<60:
            tests.append(controls[-1])
            tests.append(dict(Module=second,Via=[first],Input=y,Expected=key+'='+str(v)))
    data[key]=controls
    review.append(dict(p,Tests=tests))
for file,content in [('law-controls.json',data),('extra.json',review)]:
    with (root/file).open('x') as f: json.dump(content,f)
