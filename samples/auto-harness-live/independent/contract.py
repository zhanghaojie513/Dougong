"""Create the parent-only working set and independent claims. No access to scoring inputs."""
from pathlib import Path
import sys,os,concurrent.futures,fcntl,re
base=Path(__file__).resolve().parent
sys.path[:0]=[str(base.parent/'counterexample'),str(base.parent/'autopatch')]
import run as host
from fixtures44 import check,encode,read,sha,sandbox,node,script,subprocess
work=base.parents[2]/'artifacts/transfer45'
run=host.run=work/'study'
host.cli=work/'cli/auto-harness-live.dll'
tasks=read(base/'tasks.json')
pin=host.pin
def observe(source,t,inputs):
    # JSON-only compatibility in the isolated realm for Node's structuredClone on ordinary data.
    prelude='const structuredClone = value => JSON.parse(JSON.stringify(value));\n' if 'structuredClone(' in source else ''
    return sandbox(source=prelude+source,call=t['call'],inputs=inputs)
def freeze():
    paths=[Path(__file__),base/'tasks.json',Path(host.__file__),script,script.with_name('fixtures44.py'),
        node,Path(sys.executable).resolve(),*host.cli.parent.glob('*.dll'),*host.cli.parent.glob('*.json')]
    return {p.name:sha(p.read_bytes()) for p in paths}
def prepare(t):
    path=work/'repos'/t['repo'].replace('/','--')
    url='https://github.com/'+t['repo']+'.git'
    if not path.exists():subprocess.run(['git','clone','--no-checkout',url,path],check=True)
    def git(*args):return subprocess.check_output(['git','-C',path,*args]).decode(errors='replace')
    check(git('remote','get-url','origin').strip()==url,t['repo'])
    def show(p):return git('show',t['base']+':'+p)
    files=git('ls-tree','-r','--name-only',t['base']).splitlines()
    def sample(pattern):
        return '\n'.join(show(p)[:2400] for p in sorted(filter(lambda p:re.search(pattern,p,re.I),files),key=len)[:2])[:2800]
    source=show(t['path'])
    old=observe(source,t,t['inputs'])
    check(old and old==observe(source,t,t['inputs']),t['repo'])
    return dict(source=source,old=old,doc=sample('^readme'),test=sample(r'(^|/)(test|spec)s?(/|\.).*js$|^test\.js$'))
def parse(raw,xs):
    try:arr=host.json.loads(raw)
    except ValueError:return [None]*len(xs)
    if type(arr)!=list or len(arr)!=len(xs):return [None]*len(xs)
    parsed=[]
    for v,x in zip(arr,xs):
        if type(v)!=dict or set(v)-{'after'} not in ({'value'},{'error'}):parsed.append(None);continue
        v.setdefault('after',x)
        try:parsed.append(v if len(encode(v))<=2048 else None)
        except ValueError:parsed.append(None)
    return parsed
def consensus(a,b,old):
    check(len(a)==len(b)==len(old),'alignment')
    agreed={str(j):x for j,(x,y) in enumerate(zip(a,b)) if x is not None and encode(x)==encode(y)}
    changes=[j for j in agreed if encode(agreed[j])!=encode(old[int(j)])]
    return dict(expected=agreed,changes=changes,usable=0<len(changes)<len(agreed))
def claims(i,rec,live):
    t=tasks[i];votes=[];bills=[]
    for k in ('doc','test'):
        data=dict(issue=t['issue'],call=t['call'],inputs=t['inputs'],material=rec[k],view=k)
        raw,b=host.request(f'{i:02}-{k}','contract-'+k,data,live)
        votes.append(parse(raw,t['inputs']));bills.append(b)
    row=dict(**consensus(*votes,rec['old']),bills=bills)
    pin(run/f'{i:02}-claims.json',row,live)
    print(i,len(row['expected']),row['changes'],flush=True)
    return row
def main(action):
    check(action in ('seal','run','audit') and len(set(t['repo'] for t in tasks))==len(tasks)==18,'tasks')
    with concurrent.futures.ThreadPoolExecutor(4) as pool:
        seal=run/'parents.json'
        if action=='seal':
            check(not seal.exists(),'already sealed')
            records=list(pool.map(prepare,tasks))
            pin(seal,dict(files=freeze(),records=records),True)
            return
        data=read(seal)
        check(freeze()==data['files'],'drift')
        if action=='audit':check(list(pool.map(prepare,tasks))==data['records'],'parent drift')
        rows=list(pool.map(lambda i:claims(i,data['records'][i],action=='run'),range(len(tasks))))
        pin(run/'contracts.json',rows,action=='run')
if __name__=='__main__':
    os.umask(0o077)
    run.mkdir(exist_ok=True)
    with (run/'lock').open('a') as lock:
        fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
        main(sys.argv[1])
