import json,subprocess,shutil,sys,os,hashlib,itertools
from pathlib import Path
here=Path(__file__).resolve().parent
root=here.parents[2]/'artifacts/transfer44'
script=here/'runner.cjs'
node=Path(shutil.which('node')).resolve()
def encode(x):return json.dumps(x,ensure_ascii=True,sort_keys=True,separators=(',',':'),allow_nan=False).encode()
def sha(x):return hashlib.sha256(x).hexdigest()
def read(p):return json.loads(p.read_bytes())
def check(v,k):
    if not v:raise ValueError(k)
def sandbox(**payload):
    check(not any(c in str(node)+str(script) for c in '"\\'),'path')
    profile='(version 1)(allow default)(deny network*)(deny file-write*)(deny process-fork)(deny file-read-data (subpath "/Users") (subpath "/Volumes") (subpath "/private/var"))(allow file-read-data (subpath "'+str(node.parent.parent)+'") (literal "'+str(script)+'"))'
    try:
        return json.loads(subprocess.check_output(['/usr/bin/sandbox-exec','-p',profile,node,'--permission',
            '--experimental-vm-modules','--no-warnings','--max-old-space-size=64','--allow-fs-read='+str(script),script],
            input=encode(payload),cwd='/',timeout=5,stderr=subprocess.DEVNULL,env={'TZ':'UTC','HOME':'/var/empty'}))
    except (ValueError,subprocess.SubprocessError):return None

def sources(t):
    repo=root/'repos'/t['repo'].replace('/','--')
    url='https://github.com/'+t['repo']+'.git'
    if not repo.exists():subprocess.run(['git','clone','--no-checkout',url,repo],check=True)
    def git(*args):return subprocess.check_output(['git','-C',repo,*args]).decode()
    check(git('remote','get-url','origin').strip()==url,'repository')
    return [git('show',t['fix']+rev+':'+t['path']) for rev in ('^','')]

def mutations(x):
    if type(x)==str:
        for i in range(len(x)):
            yield x[:i]+x[i+1:]
            yield x[:i]+x[i]+x[i:]
        for s in [' ','0','a','\n','.','-','é','1','_','9','/','\\']:
            yield s+x
            yield x+s
        yield x+x
        yield x.swapcase()
        yield ''
    elif type(x)==int:
        yield from (x+1,x-1,0,1,-x)
    elif type(x)==list:
        for i,v in enumerate(x):
            for w in mutations(v):yield x[:i]+[w]+x[i+1:]

def generate(public,private):
    # Generate exclusively from visible inputs. Manual private seeds and their labels never enter feedback.
    blocked=set(map(encode,public+private))
    pool={encode(y):y for x in public for y in mutations(x) if encode(y) not in blocked}
    keys=sorted(pool,key=sha)
    return [pool[k] for k in keys[:64] if int(sha(k),16)%3],[pool[k] for k in keys[:64] if not int(sha(k),16)%3]

def fixture(t):
    a,b=sources(t)
    p,q=t['public'],t['private']
    learn,blind=generate(p,q)
    xs=p+learn+q+blind
    check(len(set(map(encode,xs)))==len(xs) and learn and blind,'overlap')
    old,new=[sandbox(source=s,call=t['call'],inputs=xs) for s in (a,b)]
    check(old and new,t['repo'])
    changed=[i for i,(x,y) in enumerate(zip(old,new,strict=True)) if encode(x)!=encode(y)]
    offset=len(p)+len(learn)
    check(0 in changed and 1 not in changed and offset in changed and offset+1 not in changed,(t['repo'],changed))
    return dict(original=sha(a.encode()),fixed=sha(b.encode()),inputs=xs,old=old,new=new,cut=offset,changed=changed)
if __name__=='__main__':
    for t in read(here/'tasks.json'):
        try:
            r=fixture(t);print(t['repo'],r['cut'],len(r['inputs']),len(r['changed']))
        except Exception as e:print('FAIL',str(e)[:150])
