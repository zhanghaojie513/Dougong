"""Offline V2 checks. Use only after the two unseen domains have been claimed."""
import json
import random
import sys
from itertools import groupby
from pathlib import Path

rng = random.Random(120217)
base=Path(sys.argv[1])
tasks=json.loads((base/'manifest.json').read_bytes())
extras={}


def probe(module,x,y):
    extras.setdefault(module,[]).append(dict(Module=module+'.js',Input=x,Expected=y))


for i in range(25):
    grid=[[rng.randint(0,1) for _ in range(8)] for _ in range(6)]
    cells={(r,c) for r,row in enumerate(grid) for c,v in enumerate(row) if v}
    sizes=[]
    while cells:
        front=[cells.pop()]
        size=0
        while front:
            r,c=front.pop()
            size+=1
            for q in [(r+1,c),(r-1,c),(r,c+1),(r,c-1)]:
                if q in cells:
                    cells.remove(q)
                    front.append(q)
        sizes.append(size)
    probe('regions',grid,sorted(sizes,reverse=True))
    prices=[rng.randrange(0,100) for _ in range(8)]
    total=sum(prices)
    discount=rng.randrange(total+1)
    parts=[divmod(x*discount,total) for x in prices]
    selected=sorted(range(len(parts)),key=lambda k:-parts[k][1])[:discount-sum(x for x,_ in parts)]
    probe('invoice',dict(prices=prices,discount=discount),[x-parts[k][0]-(k in selected) for k,x in enumerate(prices)])
    edges=[]
    d=[[0 if x==y else 999 for y in range(6)] for x in range(6)]
    for _ in range(12):
        x,y,cost=rng.randrange(6),rng.randrange(6),rng.randrange(10)
        edges.append(['n'+str(x),'n'+str(y),cost])
        d[x][y]=min(d[x][y],cost)
    for k in range(6):
        for x in range(6):
            for y in range(6):
                d[x][y]=min(d[x][y],d[x][k]+d[k][y])
    probe('distance',dict(edges=edges,start='n0',end='n5'),d[0][5] if d[0][5]<999 else None)
    text=''.join(rng.choices('😀ΩAa中',k=24))
    pairs=[[c,len(list(g))] for c,g in groupby(text)]
    probe('encode',text,pairs)
    probe('decode',pairs,text)
subset=tasks[:2]+tasks[-2:]
for t in subset:
    for f in t['Files']:
        t['Tests'].extend(extras.get(f[:-3],[]))
(base/'extra-checks.json').write_text(json.dumps(subset))
