from pathlib import Path
import hashlib,json,os,re,subprocess,sys,shutil,concurrent.futures
here=Path(__file__).resolve().parent
root=here.parents[2]/'artifacts/transfer46'
run=root/'study'
node=Path(shutil.which('node')).resolve()
script=here/'runner.cjs'
def encode(x):return json.dumps(x,sort_keys=True,ensure_ascii=True,separators=(',',':'),allow_nan=False).encode()
def sha(x):return hashlib.sha256(x).hexdigest()
def read(p):return json.loads(p.read_bytes())
def check(v,m):
    if not v:raise ValueError(m)
def pin(p,x,live):
    if live and not p.exists():
        with p.open('xb') as f:f.write(encode(x))
    check(p.read_bytes()==encode(x),str(p))
tasks=read(here/'tasks.json')
env={'HOME':'/var/empty','TZ':'UTC'}
def source(t,rev):
    path=root/'repos'/t['repo'].replace('/','--')
    url='https://github.com/'+t['repo']+'.git'
    if not path.exists():subprocess.run(['git','clone','--no-checkout',url,path],check=True,env=dict(env,PATH=os.environ['PATH']))
    def git(*args):return subprocess.check_output(['git','-C',path,*args],env=dict(env,PATH=os.environ['PATH'])).decode()
    check(git('remote','get-url','origin').strip()==url,'origin')
    return git('show',rev+':'+t['path'])
def bundle(code):
    deps=sorted(set(re.findall(r"require\('([a-zA-Z0-9_./-]+)'\)",code)))
    if not deps:return 'var libs={};'
    check(all('..' not in d and not d.startswith(('/','.')) for d in deps),'dependency')
    def load(d):
        if d in ('es-abstract/es2017','es-abstract/es7','es-abstract/es2019'):
            year='2016' if d.endswith('/es7') else d[-4:]
            names=sorted(set(re.findall(r'ES\.(\w+)\(',code)))
            return '{'+','.join(n+":require('es-abstract/"+year+"/"+n+"')" for n in names)+'}'
        return "require('"+d+"')"
    text='module.exports={'+','.join("'"+d+"':"+load(d) for d in deps)+'}'
    return subprocess.check_output([str(node),root/'deps/node_modules/esbuild/bin/esbuild','--bundle','--platform=browser','--global-name=libs','--minify'],input=text.encode(),cwd=root/'deps',env=dict(env,PATH=os.environ['PATH'])).decode()
def program(t,xs,expr):
    check(re.fullmatch(r'(String|Array)(\.prototype)?\.\w+',expr) or expr=='candidate','api')
    return '''(function(f){function exercise(f,x,trace){'''+t['call']+'''}
return JSON.stringify('''+encode(xs).decode()+'''.map(x=>{let trace=[];try{let value=exercise(f,x,trace);return {trace,value:value===undefined?{$undefined:true}:value}}catch(e){return {trace,error:e.name}}}));})('''+expr+')'
def execute(t,xs,code=None,libs=''):
    profile='(version 1)(allow default)(deny network*)(deny file-write*)(deny process-fork)(deny file-read-data (subpath "/Users") (subpath "/Volumes") (subpath "/private/var"))(allow file-read-data (subpath "'+str(node.parent.parent)+'") (literal "'+str(script)+'"))'
    payload=dict(bundle=libs,source=code,entry=t['entry'],api=t['api'],program=program(t,xs,'candidate'))
    try:
        return json.loads(subprocess.check_output(['/usr/bin/sandbox-exec','-p',profile,node,'--permission','--no-warnings',
            '--allow-fs-read='+str(script),'--max-old-space-size=96',script],env=env,input=encode(payload),cwd='/',
            timeout=5,stderr=subprocess.DEVNULL))
    except (ValueError,subprocess.SubprocessError):return None
def oracle(t,xs):
    a=execute(t,xs)
    b=json.loads(subprocess.check_output([root/'jsc'],env=env,cwd='/',input=program(t,xs,t['api']).encode(),timeout=5))
    check(a and encode(a)==encode(b) and len(a)==len(xs),t['repo']+' engine mismatch')
    return a
def prepare(t):
    code=source(t,t['base'])
    libs=bundle(code)
    xs=t['public']+t['guard']
    reference=oracle(t,xs)
    old=execute(t,xs,code,libs)
    check(old,t['repo']+' execution')
    bits=[encode(a)==encode(b) for a,b in zip(old,reference,strict=True)]
    check(bits[:2]==[False,True] and not all(bits[2:]) and any(bits[2:]),(t['repo'],bits,old[:2],reference[:2]))
    return dict(code=code,libs=libs,old=old,expected=reference,bits=bits)
if __name__=='__main__':
    def probe(t):
        try:print(t['repo'],prepare(t)['bits'],flush=True)
        except Exception as e:print('FAIL',str(e)[:280])
    with concurrent.futures.ThreadPoolExecutor(4) as pool:list(pool.map(probe,tasks))
