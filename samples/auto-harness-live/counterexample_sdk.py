"""Exploratory SDK integration. Fresh double mutations; never expose primary holdout labels."""
import sys,fcntl,concurrent.futures
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent/'counterexample'))
import study as primary
from fixtures44 import *
directory=root/'sdk'
host=primary.provider
pin=host.pin
host.cli=root/'sdk-cli/auto-harness-live.dll'
host.run=directory

def corpus(i):
    t=primary.tasks[i]
    ref=read(primary.directory/'seal.json')['refs'][i]
    blocked=set(map(encode,ref['inputs']))
    pool={encode(z):z for x in t['public'] for y in mutations(x) for z in mutations(y) if encode(z) not in blocked}
    additional=[pool[k] for k in sorted(pool,key=sha)[:200]]
    xs=ref['inputs'][:ref['cut']]+additional
    cut=len(xs)-len(additional)//2
    a,b=sources(t)
    check(sha(a.encode())==ref['original'] and sha(b.encode())==ref['fixed'],'source')
    before,expected=[sandbox(source=s,inputs=xs,call=t['call']) for s in (a,b)]
    check(before and expected,'reference')
    probes=[dict(Input=encode(x).decode(),Original=encode(y).decode(),Expected=encode(z).decode())
        for x,y,z in zip(xs,before,expected,strict=True)]
    check(len(set(p['Input'] for p in probes))==len(probes),'overlap')
    for part in (probes[:cut],probes[cut:]):
        check({p['Original']==p['Expected'] for p in part}=={True,False},t['repo'])
    return dict(Feedback=probes[:cut],Holdout=probes[cut:],Budget=3)

def initial(i):
    item=read(primary.directory/f'0-{i:02}-initial.json')
    raw=item['response'].get('text','').strip()
    if raw.startswith('```') and raw.endswith('```'):raw=raw.partition('\n')[2][:-3].strip()
    return raw if raw and item['response'].get('stop')!='length' else '/* no complete response */'

def trial(i,arm,spec,live):
    key=f'{i:02}-{arm}'
    t=primary.tasks[i]
    source=sources(t)[0]
    batch=spec['cases'][str(i)]
    probes=batch['Feedback']+batch['Holdout']
    xs=[json.loads(p['Input']) for p in probes]
    public=[dict(input=json.loads(p['Input']),original=json.loads(p['Original']),expected=json.loads(p['Expected']))
            for p in probes[:2]]
    bills=[];history=[];applied=[]
    with subprocess.Popen(['dotnet',host.cli,'repository-counterexamples'],stdin=subprocess.PIPE,stdout=subprocess.PIPE) as child:
        def send(value):
            child.stdin.write(encode(value)+b'\n')
            child.stdin.flush()
        try:
            send(batch)
            while True:
                msg=json.loads(child.stdout.readline())
                if 'revision' in msg:
                    request=msg['revision']
                    n=request['Round']
                    if n==1:op=spec['initial'][str(i)]
                    else:
                        witnesses=[dict(kind=['regression','unfixed','divergent'][w['Kind']],
                            input=json.loads(w['Probe']['Input']),original=json.loads(w['Probe']['Original']),
                            expected=json.loads(w['Probe']['Expected']),actual=json.loads(w['Actual'])) for w in request['Witnesses']]
                        history.append(dict(reason=request['Rejection'],examples=witnesses))
                        data=dict(source=source,call=t['call'],public=public,previous=request['Previous'],feedback=history,
                            runtime='Classic script. Define transform in script scope. Module-length source is passed as a string.')
                        if arm=='learned':data['lessons']=spec['policy']
                        op,bill=host.request(key+'-'+str(n),'rewrite-js',data,live)
                        bills.append(bill)
                    send(op if op and len(op)<=9000 else '/* no complete response */')
                elif 'apply' in msg:
                    change=sandbox(program=msg['apply'],context=dict(source=source))
                    result=None
                    if change and change!=source:
                        result=sandbox(source=change,call=t['call'],inputs=xs)
                    if not result:send(dict(Source=None,Results=None))
                    else:
                        applied.append(sha(change.encode()))
                        send(dict(Source=change,Results=[encode(v).decode() for v in result]))
                else:
                    check('passed' in msg and child.wait(timeout=10)==0,key)
                    break
        finally:
            if child.poll() is None:child.kill()
    row=dict(index=i,arm=arm,repo=t['repo'],bills=bills,patches=applied,**msg)
    pin(directory/(key+'.json'),row,live)
    print(key,row['passed'],[a['Rejection'] for a in msg['Attempts']],flush=True)
    return row

def main(action):
    check(action in ('run','seal','audit'),'action')
    indices=range(6,15)
    files=primary.frozen()
    files['driver']=sha(Path(__file__).read_bytes())
    with concurrent.futures.ThreadPoolExecutor(4) as pool:
        cases=dict(zip(map(str,indices),pool.map(corpus,indices)))
        spec=dict(files=files,cases=cases,initial={str(i):initial(i) for i in indices},
                  policy=read(primary.directory/'policy-4.json'))
        pin(directory/'seal.json',spec,action=='seal')
        if action=='seal':return
        jobs=[(i,a) for i in indices for a in (('plain','learned') if i%2 else ('learned','plain'))]
        rows=list(pool.map(lambda j:trial(*j,spec,action=='run'),jobs))
        pin(directory/'report.json',dict(rows=rows,seal=sha(encode(spec))),action=='run')
if __name__=='__main__':
    os.umask(0o077)
    directory.mkdir(exist_ok=True)
    with (directory/'lock').open('a') as lock:
        fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
        main(sys.argv[1])
