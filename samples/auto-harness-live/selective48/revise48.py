"""Quarantine on extra observations. One independent development revision, no changes to held-out answers."""
import run48 as original
from observe48 import *
import concurrent.futures
extra=folder/'revision'

def rerun(row):
    r,p=repair(row['index'],row['rep'],False)
    check(r==row,'old receipt')
    return r,p

def main48(write):
    extra.mkdir(exist_ok=True)
    stamp={p.name:sha(p.read_bytes()) for p in (Path(__file__),here48/'observe48.py',folder/'selection.json',folder/'seal.json')}
    pin(extra/'seal.json',stamp,write)
    data=read(folder/'selection.json')
    with concurrent.futures.ThreadPoolExecutor(4) as pool:
        train=list(pool.map(rerun,data['train']))
        held=list(pool.map(rerun,data['held']))
    bills=[];quarantine=[];revised=[]
    for row,p in train:
        i=row['index'];h=row['approved']
        if h is None:continue
        why=inspect(i,p[h])
        if why is None:continue
        t=tasks[i];r=record(i)
        quarantine.append(dict(index=i,patch=h,reason=why))
        body=dict(api=t['api'],source=r['code'],exercise=t['call'],previousCandidate=p[h],
            additionalObservation=watch,disagreement=why,
            instruction='Match the native side effects as well as the result. Return edits against the ORIGINAL source.')
        original.folder=extra
        try:text,bill=dispatch(f'revise-{i}',body,16384,write)
        finally:original.folder=folder
        bills.append(bill)
        code=apply(r['code'],edits(text))
        error=assess(i,code) or inspect(i,code)
        row['approved']=None
        if error is None:
            row['approved']=sha(code.encode())
            p[row['approved']]=code
        revised.append(dict(index=i,patch=row['approved'],error=error))
    waves=[]
    for k in (2,4,6):
        proposals=local(train[:k])
        waves.append({i:c for i,c in proposals.items() if inspect(i,c) is None})
    chosen=[]
    for row,p in held:
        i=row['index'];h=row['approved']
        direct=h if h and inspect(i,p[h]) is None else None
        choices=[direct]
        for wave in waves:
            if i in wave:
                key=sha(wave[i].encode())
                p[key]=wave[i]
                choices.append(key)
            else:choices.append(direct)
        chosen.append(dict(index=i,rep=row['rep'],choices=choices))
    result=dict(quarantine=quarantine,revisions=revised,bills=bills,chosen=chosen,
        hits=[sorted(wave) for wave in waves])
    pin(extra/'choices.json',result,write)
    for r,(_,p) in zip(chosen,held):
        r['passed']=[bool(h and assess(r['index'],p[h],True) is None and inspect(r['index'],p[h],True) is None)
                     for h in r['choices']]
    result['arms']=[]
    for g in range(4):
        training=train[:2*g]
        used=training+[(r,p) for r,p in held if not g or r['index'] not in waves[g-1]]
        charge=[a['bill'] for row,_ in used for a in row['attempts']]
        charge.extend(b for b,q in zip(bills,quarantine) if q['index']<2*g)
        result['arms'].append(dict(rounds=[sum(r['passed'][g] for r in chosen if r['rep']==j) for j in range(2)],
            costs=costs(charge)))
    result['replay']=[dict(index=r['index'],passed=bool(r['approved'] and
            assess(r['index'],p[r['approved']],True) is None and inspect(r['index'],p[r['approved']],True) is None))
            for r,p in train]
    result['originalHits']=[dict(index=i,check=inspect(i,c)) for i,c in local([rerun(r) for r in read(folder/'selection.json')['train']]).items()]
    pin(published/'revision.json',result,write)
    print(revised,result['hits'],result['arms'],result['originalHits'])
if __name__=='__main__':
    os.umask(0o077)
    check(sys.argv[1:] in (['run'],['audit']),'mode')
    with (folder/'lock').open('a') as lock:
        fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
        main48(sys.argv[1]=='run')
