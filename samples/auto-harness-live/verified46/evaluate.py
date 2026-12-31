"""Development-only rewrite induction and paired application on frozen, unseen repositories."""
from live import *
import math,difflib
from functools import lru_cache
@lru_cache(None)
def record(i):return read(run/f'parent-{i}.json')
def edits(raw):
    raw=raw.strip()
    if raw.startswith('```') and raw.endswith('```'):raw=raw.partition('\n')[2][:-3].strip()
    try:
        v=json.loads(raw)
        if type(v)==list and 1<=len(v)<=4 and all(type(e)==dict and set(e)=={'old','new'} and
                all(type(s)==str and len(s)<=4096 for s in e.values()) for e in v):return v
    except ValueError:pass
    return []
def apply(src,changes):
    if not changes:return None
    spans=[]
    for e in changes:
        a,b=e['old'],e['new']
        if not a or src.count(a)!=1 or a==b:return None
        pos=src.index(a)
        spans.append((pos,pos+len(a),b))
    out=src;end=len(src)
    for i,j,s in sorted(spans,reverse=True):
        if j>end:return None
        out=out[:i]+s+out[j:]
        end=i
    try:out.encode()
    except UnicodeError:return None
    return out if out!=src else None

def induce(src,target):
    # Derive replacement spans from successful edits. No defect or repository vocabulary.
    ops=[(a,b,c,d) for tag,a,b,c,d in difflib.SequenceMatcher(None,src,target,autojunk=False).get_opcodes() if tag!='equal']
    if not ops or len(ops)>12:return []
    rules=[]
    for width in (0,4,12,32):
        chunks=[]
        for a,b,c,d in ops:
            if chunks and a-chunks[-1][1]<=2*width:
                chunks[-1][1]=b;chunks[-1][3]=d
            else:chunks.append([a,b,c,d])
        change=[]
        for a,b,c,d in chunks:
            left=min(a,c,width);right=min(len(src)-b,len(target)-d,width)
            change.append(dict(old=src[a-left:b+right],new=target[c-left:d+right]))
        if apply(src,change)==target:rules.append(change)
    # Repeated identical local differences can yield one reusable transformation.
    pairs={(src[a:b],target[c:d]) for a,b,c,d in ops}
    if len(pairs)==1:
        a,b=next(iter(pairs))
        if len(a)>=3 and src.replace(a,b)==target:rules.append(dict(old=a,new=b))
    return rules

def transfer(src,rule):
    if isinstance(rule,list):return apply(src,rule)
    a,b=rule['old'],rule['new']
    return src.replace(a,b) if 0<src.count(a)<=12 else None

@lru_cache(None)
def validate(i,code):
    if not code or code==record(i)['code']:return False
    t=tasks[i];xs=t['public']+t['guard']
    expected=record(i)['expected']
    def probe(args):return execute(t,args,code,record(i)['libs'])
    return encode(probe(xs))==encode(expected) and encode(probe(xs[::-1]))==encode(expected[::-1])
def direct(i,rep,m):
    key=f'{m}-{rep}-{i:02}'
    obj=read(run/(key+'.json'));r=obj['response']
    code=None
    if r.get('model')==models[m] and r.get('stop')=='end_turn':
        code=apply(record(i)['code'],edits(r.get('text','')))
    bill=dict(key=key,dispatch=obj['intent']['dispatch'],response=sha(encode(r)),
        tokens=r['input']+r['output'] if r.get('input') and r.get('output') else None,
        seconds=r.get('seconds'),error=r.get('error'),stop=r.get('stop'))
    return code,bill

def bank(m,live):
    rules={};retained={};generations=[];dev=[]
    for start in (0,2,4):
        for i in range(start,start+2):
            code,bill=direct(i,0,m)
            ok=validate(i,code)
            dev.append(dict(index=i,bill=bill,accepted=ok,patch=sha(code.encode()) if code else None))
            if ok:
                retained[i]=code
                for rule in induce(record(i)['code'],code):
                    key=sha(encode(rule))
                    if key not in rules:rules[key]=dict(rule=rule,origin=i)
        for i,code in retained.items():
            validate.cache_clear()
            check(validate(i,code),'prior regression')
        candidates=[]
        for key,row in rules.items():
            passes=[];reject=[]
            for i in range(start+2):
                code=transfer(record(i)['code'],row['rule'])
                if code:
                    (passes if validate(i,code) else reject).append(i)
            if passes and not reject:
                candidates.append(dict(id=key,support=passes,origin=row['origin'],durable=len(passes)>=2))
        generations.append(candidates)
        pin(run/f'{m}-wave-{start}.json',dict(candidates=candidates,rules=rules,
            retained={str(i):sha(c.encode()) for i,c in retained.items()}),live)
    return dev,generations,rules

def decide(m,live):
    dev,waves,rules=bank(m,live)
    rows=[];patches={}
    for i in range(6,16):
        choices={};seen={};trials=[]
        for k,wave in enumerate(waves,1):
            for durable in (False,True):
                name=('durable' if durable else 'g')+str(k)
                for item in wave:
                    if durable and not item['durable']:continue
                    code=transfer(record(i)['code'],rules[item['id']]['rule'])
                    if not code:continue
                    h=sha(code.encode())
                    if h not in seen:
                        seen[h]=validate(i,code)
                        trials.append(dict(patch=h,accepted=seen[h],rule=item['id']))
                    if seen[h]:
                        patches[i,h]=code
                        choices[name]=h
                        break
        for rep in range(2):
            code,bill=direct(i,rep,m)
            h=sha(code.encode()) if code else None
            if h:patches[i,h]=code
            rows.append(dict(index=i,rep=rep,bill=bill,direct=h,accepted=validate(i,code),bank=choices,trials=trials))
    item=dict(model=models[m],training=dev,waves=waves,rows=rows)
    pin(run/f'{m}-selection.json',item,live)
    return item,patches

def verdict(rows,training):
    totals={a:sum(r['marks'][a] for r in rows) for a in rows[0]['marks']}
    costs={};rounds=[{a:sum(r['marks'][a] for r in rows if r['rep']==rep) for a in totals} for rep in range(2)]
    for a in totals:
        base=[] if a=='direct' else training[:2*int(a[-1])]
        bills=[r['bill'] for r in base]+[r['bill'] for r in rows if a not in r['bank']]
        costs[a]=dict(calls=len(bills),tokens=sum(b['tokens'] or 0 for b in bills),seconds=math.fsum(b['seconds'] or 0 for b in bills))
    units=[sum(int(r['marks']['g3'])-int(r['marks']['direct']) for r in rows if r['index']==i) for i in range(6,16)]
    w=sum(x>0 for x in units);l=sum(x<0 for x in units)
    p=sum(math.comb(w+l,k) for k in range(w,w+l+1))/2**(w+l)
    complete=all(r['bill']['tokens'] and r['bill']['seconds'] for r in training+rows)
    efficient=complete and all(totals['g3']*costs['direct'][j]>totals['direct']*costs['g3'][j] for j in ('seconds','tokens'))
    eligible=efficient and p<=.025 and not l and all(r['g3']>r['direct'] for r in rounds) and totals['g3']>totals['g2']>totals['g1']
    return dict(total=totals,rounds=rounds,costs=costs,wins=w,losses=l,p=p,efficient=efficient,eligible=eligible)
