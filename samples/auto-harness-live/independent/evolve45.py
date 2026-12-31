"""Parent-only evolution. This module never opens a checkout or a grading fixture."""
from contract import *
import json,difflib,math
def normalized(votes,old):
    # Consider one extra serialization layer per response, with unchanged observations as anchors.
    def decode(v):
        if not v or type(v.get('value'))!=str:return v
        try:
            parsed=json.loads(v['value'])
            encode(parsed)
        except ValueError:return v
        return dict(v,value=parsed)
    def hits(vs):return sum(encode(v)==encode(o) for v,o in zip(vs,old,strict=True))
    alt=list(map(decode,votes))
    return alt if hits(alt)>hits(votes) else votes

def infer(i,rec):
    votes=[]
    for k in ('doc','test'):
        resp=read(run/f'{i:02}-{k}.json')['response']
        raw=resp.get('text','').strip()
        if raw.startswith('```') and raw.endswith('```'):raw=raw.partition('\n')[2][:-3].strip()
        arr=parse(raw if resp.get('stop')!='length' else '',tasks[i]['inputs'])
        votes.append(normalized(arr,rec['old']))
    return consensus(*votes,rec['old'])

def apply(source,edits):
    if type(edits)!=list or not 1<=len(edits)<=4:return None
    spans=[]
    for e in edits:
        if type(e)!=dict or set(e)!={'old','new'} or not all(type(x)==str for x in e.values()):return None
        a,b=e['old'],e['new']
        if not a or source.count(a)!=1 or a==b or len(b)>4096:return None
        start=source.index(a)
        spans.append((start,start+len(a),b))
    end=len(source);result=source
    for start,stop,b in sorted(spans,reverse=True):
        if stop>end:return None
        result=result[:start]+b+result[stop:]
        end=start
    try:result.encode()
    except UnicodeError:return None
    return result if result!=source else None

def verify(claim,out):
    if not out or not claim['usable']:return False
    return all(encode(out[int(j)])==encode(v) for j,v in claim['expected'].items())

def select(previous,current):
    # An accepted case is immutable. No unverified patch escapes on abstention.
    return previous or (current['patch'] if current['accepted'] else None)

def freeze_repair():
    return dict(runtime=freeze(),driver=sha(Path(__file__).read_bytes()),
        parents=sha((run/'parents.json').read_bytes()),contracts=sha((run/'contracts.json').read_bytes()),
        blindCommitment=sha((base/'blind.json').read_bytes()))

def main(action):
    check(action in ('seal','run','audit'),'action')
    records=read(run/'parents.json')
    check(freeze()==records['files'],'runtime')
    records=records['records']
    claims=[infer(i,r) for i,r in enumerate(records)]
    spec=dict(files=freeze_repair(),claims=claims)
    pin(run/'design.json',spec,action=='seal')
    if action=='seal':return
    live=action=='run'
    policies=[];learning=[];rows={}
    def propose(i,rep,arm):
        key=f'{rep}-{i:02}-{arm}'
        rec=records[i];t=tasks[i];claim=claims[i]
        source=rec['source']
        payload=dict(issue=t['issue'],call=t['call'],source=source)
        if arm!='direct':
            prior=rows[i,rep]['attempts']['direct']
            payload['previous']=prior['edits']
            payload['observations']=[dict(input=t['inputs'][int(j)],before=rec['old'][int(j)],expected=v,
                previous=prior['out'][int(j)] if prior['out'] else None) for j,v in claim['expected'].items()]
            if arm!='plain':payload['lessons']=policies[int(arm[1:])-1]
        raw,bill=host.request(key,'repair-independent',payload,live)
        try:edits=json.loads(raw)
        except ValueError:edits=None
        patch=apply(source,edits)
        out=observe(patch,t,t['inputs']) if patch else None
        if out and out!=observe(patch,t,t['inputs']):out=None
        h=sha(patch.encode()) if patch else None
        result=dict(bill=bill,edits=edits if patch else None,out=out,patch=h,accepted=verify(claim,out))
        pin(run/(key+'-trial.json'),result,live)
        return result
    def stage(i,rep,arms):
        row=rows.setdefault((i,rep),dict(index=i,rep=rep,attempts={},snapshots=[]))
        attempts=row['attempts']
        for arm in arms:
            if arm!='direct' and not claims[i]['usable']:continue
            attempts[arm]=propose(i,rep,arm)
            previous=row['snapshots'][-1] if row['snapshots'] else None
            row['snapshots'].append(select(previous,attempts[arm]))
        print(rep,i,[(a,x['accepted']) for a,x in attempts.items()],flush=True)
    with concurrent.futures.ThreadPoolExecutor(4) as pool:
        for wave in range(3):
            end=2*(wave+1)
            list(pool.map(lambda i:stage(i,0,['direct','plain']),range(end-2,end)))
            examples=[]
            for i in range(end):
                r=rows[i,0]
                examples.append(dict(usable=claims[i]['usable'],attempts=[
                    dict(edits=str(a['edits'])[:700],accepted=a['accepted'],runs=bool(a['out']),
                    mismatches=[dict(expected=e,observed=a['out'][int(j)]) for j,e in claims[i]['expected'].items()
                        if a['out'] and encode(a['out'][int(j)])!=encode(e)][:2])
                    for a in r['attempts'].values()]))
            p,b=host.request('lesson-'+str(wave),'learn-js',dict(previous=policies[-1] if policies else '',trials=examples),live)
            learning.append(b)
            policies.append(p[:900] or (policies[-1] if policies else ''))
            pin(run/f'policy-{wave}.json',policies[-1],live)
            list(pool.map(lambda i:stage(i,0,['g'+str(wave+1)]),range(end)))
            # Reapply every incumbent against the original checkout before extending the archive.
            for i in range(end):
                r=rows[i,0];inc=r['snapshots'][-1]
                if inc:
                    a=next(a for a in r['attempts'].values() if a['patch']==inc)
                    src=apply(records[i]['source'],a['edits'])
                    check(sha(src.encode())==inc and verify(claims[i],observe(src,tasks[i],tasks[i]['inputs'])),'replay')
            pin(run/f'retain-{wave}.json',[rows[i,0]['snapshots'][-1] for i in range(end)],live)
        for rep in range(2):
            list(pool.map(lambda i:stage(i,rep,['direct','plain']+(['g1','g2','g3'] if (rep+i)%2 else ['g3','g2','g1'])),range(6,18)))
    # Compare snapshots in chronological order regardless of actual request order.
    for (i,rep),row in rows.items():
        if i<6:continue
        winner=None;row['snapshots']=[]
        for arm in ('direct','plain','g1','g2','g3'):
            if arm in row['attempts']:winner=select(winner,row['attempts'][arm])
            row['snapshots'].append(winner)
    check(spec['files']==freeze_repair(),'final drift')
    pin(run/'decisions.json',dict(rows=list(rows.values()),learning=learning,
        policies=[sha(p.encode()) for p in policies],design=sha(encode(spec))),live)
if __name__=='__main__':
    os.umask(0o077)
    with (run/'lock').open('a') as lock:
        fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
        main(sys.argv[1])
