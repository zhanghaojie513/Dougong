"""Dual-engine intervention, no historical fixes, no private answers in model context."""
from pathlib import Path
import sys,fcntl,time,uuid
here48=Path(__file__).resolve().parent
sys.path.insert(0,str(here48.parent/'verified46'))
from challenge import mutations
from evaluate import *
folder=root.parent/'transfer48'
published=here48.parents[2]/'docs/auto-harness-history/study-48'
client=here48.parent/'bin/Release/net11.0/auto-harness-live.dll'
model=models[1]

def split(t):
    # The scoring shard is never used for feedback or selection.
    variants=mutations(t)
    a=[x for x in variants if int(sha(encode(x)),16)%3]
    b=[x for x in variants if not int(sha(encode(x)),16)%3]
    if not a or not b:
        ordered=sorted(variants,key=lambda x:sha(encode(x)))
        b,a=ordered[::3],[x for j,x in enumerate(ordered) if j%3]
    check(a and b,'empty split')
    return t['public']+t['guard']+a,b

@lru_cache(None)
def reference(i,hidden):
    xs=split(tasks[i])[int(hidden)]
    return xs,oracle(tasks[i],xs)

def assess(i,code,hidden=False):
    if not code:return 'no executable edit'
    xs,expected=reference(i,hidden)
    for rev in (False,True):
        args=xs[::-1] if rev else xs
        out=execute(tasks[i],args,code,record(i)['libs'])
        if not out or len(out)!=len(xs):return 'execution failed'
        if rev:out.reverse()
        for j,(a,b) in enumerate(zip(out,expected)):
            if encode(a)!=encode(b):return dict(x=xs[j],actual=a,expected=b,reverse=rev)
    return None

def dispatch(key,body,limit,write):
    payload=dict(model=model,temperature=0,max_tokens=limit,thinking={'type':'disabled'},system=prompt,
        messages=[dict(role='user',content=encode(body).decode())])
    start=folder/(key+'.start');path=folder/(key+'.json')
    if write and not path.exists():
        if start.exists():r=dict(error='interrupted')
        else:
            pin(start,dict(dispatch=uuid.uuid4().hex,input=sha(encode(payload))),True)
            r=send(model,payload)
        pin(path,dict(intent=read(start),response=r),True)
    obj=read(path);r=obj['response']
    check(obj['intent']==read(start) and obj['intent']['input']==sha(encode(payload)),key)
    b=dict(**obj['intent'],key=key,limit=limit,response=sha(encode(r)),stop=r.get('stop'),error=r.get('error'),
        tokens=r['input']+r['output'] if r.get('input') and r.get('output') else None,seconds=r.get('seconds'))
    if write:print(key,b['stop'],b['tokens'],flush=True)
    return r.get('text','') if r.get('model')==model and r.get('stop')=='end_turn' else '',b

def repair(i,rep,write):
    t=tasks[i];r=record(i)
    body=dict(api=t['api'],source=r['code'],exercise=t['call'],observations=[
        dict(x=x,actual=r['old'][j],expected=r['expected'][j]) for j,x in enumerate(t['public'])])
    attempts=[];patches={}
    for j,limit in enumerate((8192,16384)):
        text,bill=dispatch(f'{i:02}-{rep}-{j}',body,limit,write)
        change=edits(text)
        code=apply(r['code'],change)
        why=assess(i,code)
        h=sha(code.encode()) if code else None
        if code:patches[h]=code
        attempts.append(dict(bill=bill,patch=h,feedback=why))
        if why is None or bill['error']:break
        body.update(previous=change,failure=why,instruction='Regenerate a complete replacement edit list against original source.')
    return dict(index=i,rep=rep,attempts=attempts,approved=h if why is None else None),patches

def local(train):
    examples=[dict(Commit=tasks[r['index']]['base'],Before=record(r['index'])['code'],After=p[r['approved']])
              for r,p in train if r['approved']]
    texts=[record(i)['code'] for i in range(6,16)]
    variants=json.loads(subprocess.check_output(['dotnet',client,'repository-local-transfer'],
        input=encode(dict(examples=examples,texts=texts))))
    return {i:v[0] for i,v in enumerate(variants,6) if len(v)==1 and assess(i,v[0]) is None}

def costs(bills):
    return dict(calls=len(bills),complete=all(b['tokens'] and b['seconds'] for b in bills),
        tokens=sum(b['tokens'] or 0 for b in bills),seconds=math.fsum(b['seconds'] or 0 for b in bills))
def main(mode):
    write=mode=='run'
    check(mode in ('seal','run','audit'),'mode')
    pin(run/'seal.json',freeze(),False)
    files=[Path(__file__),here/'challenge.py',client,client.parent/'Dougong.Evolution.dll']
    stamp=dict(inputs=sha(encode(freeze())),files={p.name:sha(p.read_bytes()) for p in files})
    pin(folder/'seal.json',stamp,mode=='seal')
    if mode=='seal':
        for t in tasks:split(t)
        return
    with concurrent.futures.ThreadPoolExecutor(4) as pool:
        train=list(pool.map(lambda i:repair(i,0,write),range(6)))
        waves=[local(train[:k]) for k in (2,4,6)]
        routes=[{str(i):sha(c.encode()) for i,c in wave.items()} for wave in waves]
        pin(folder/'routes.json',routes,write)
        held=list(pool.map(lambda x:repair(*x,write),[(i,r) for r in range(2) for i in range(6,16)]))
    data=dict(model=model,train=[r for r,_ in train],held=[r for r,_ in held],routes=routes)
    pin(folder/'selection.json',data,write)
    pin(folder/'seal.json',stamp,False)
    bills=[a['bill'] for r,_ in train+held for a in r['attempts']]
    check(len(bills)==len(list(folder.glob('*.start')))==len(set(b['dispatch'] for b in bills)),'dispatch count')
    for r,p in train+held:
        i=r['index']
        for wave in waves:
            if i in wave:p[sha(wave[i].encode())]=wave[i]
        r['scores']={h:assess(i,c,True) is None for h,c in p.items()}
    stats=[]
    for g in range(4):
        used=train[:2*g];wins=[0,0];approved=0
        for row,_ in held:
            hit=routes[g-1].get(str(row['index'])) if g else None
            if not hit:used.append((row,None))
            h=hit or row['approved']
            if h:approved+=1;wins[row['rep']]+=row['scores'][h]
        stats.append(dict(approved=approved,rounds=wins,full=costs([a['bill'] for row,_ in used for a in row['attempts']])))
    data.update(actual=costs(bills),arms=stats,inputs=[list(map(len,split(t))) for t in tasks])
    pin(folder/'result.json',data,write)
    path=published/'report.json'
    if write:
        published.mkdir(parents=True,exist_ok=True)
        if not path.exists():path.write_text(json.dumps(data,indent=2)+'\n')
    check(encode(data)==encode(read(path)),'published')
    print(data['actual'],stats,routes)
if __name__=='__main__':
    os.umask(0o077)
    with (folder/'lock').open('a') as f:
        fcntl.flock(f,fcntl.LOCK_EX|fcntl.LOCK_NB)
        main(sys.argv[1])
