import json, hashlib, os, subprocess, shutil, functools
from pathlib import Path
from tasks import cases
here=Path(__file__).resolve().parent
root=here.parents[2]/'artifacts/transfer42'
node=Path(shutil.which('node')).resolve()
def sha(b):return hashlib.sha256(b).hexdigest()
def git(repo,*args):
    return subprocess.check_output(['git','-C',repo,*args]).decode()
def source(case):
    name,fix,path,*_=case
    local=root/'repos'/name.replace('/','--')
    if not local.exists():subprocess.run(['git','clone','--no-checkout','https://github.com/'+name+'.git',local],check=True)
    if git(local,'remote','get-url','origin').strip()!='https://github.com/'+name+'.git':raise ValueError(name)
    return tuple(git(local,'show',fix+suffix+':'+path) for suffix in ['^',''])
probe=here/'probe.cjs'
profile='(version 1)(allow default)(deny network*)(deny file-write*)(deny process-fork)(deny file-read-data (subpath "/Users") (subpath "/Volumes") (subpath "/private/var"))(allow file-read-data (subpath "'+str(node.parent.parent)+'") (literal "'+str(probe)+'"))'
def execute(code,call,x):
    data=json.dumps(dict(source=code,call=call,x=x))
    try:
        p=subprocess.run(['/usr/bin/sandbox-exec','-p',profile,str(node),'--permission','--experimental-vm-modules',
            '--no-warnings','--max-old-space-size=64','--allow-fs-read='+str(probe),str(probe)],input=data,cwd='/',
            capture_output=True,text=True,timeout=2,env={'TZ':'UTC','HOME':'/var/empty'})
        if p.returncode:return None
        return json.loads(p.stdout)
    except (ValueError,subprocess.TimeoutExpired):return None

def fixture(case):
    name,fix,path,issue,call,xs=case
    before,after=source(case)
    a,b=[[execute(s,call,x) for x in xs] for s in (before,after)]
    bits=[json.dumps(x,sort_keys=True)==json.dumps(y,sort_keys=True) for x,y in zip(a,b,strict=True)]
    if None in a+b or bits[:2]!=[False,True] or all(bits[2:]) or not any(bits[2:]):
        raise ValueError(name,a,b)
    return dict(repo=name,fix=fix,path=path,original=sha(before.encode()),fixed=sha(after.encode()),before=bits,expected=b)
if __name__=='__main__':
    from concurrent.futures import ThreadPoolExecutor
    def check(c):
        try:print(c[0],fixture(c)['before'],flush=True)
        except Exception as e:print('FAILED',str(e)[:450],flush=True)
    with ThreadPoolExecutor(5) as pool:list(pool.map(check,cases))
