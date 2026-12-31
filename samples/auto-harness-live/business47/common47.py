from pathlib import Path
import ast,json,hashlib,subprocess,sys,os
home=Path(__file__).resolve().parent
root=home.parents[2]/'artifacts/transfer47'
study=root/'study'
report=home.parents[2]/'docs/auto-harness-history/study-47'
def check(ok,label):
    if not ok:raise ValueError(label)
def encode(x):return json.dumps(x,sort_keys=True,ensure_ascii=True,separators=(',',':'),allow_nan=False).encode()
def digest(x):return hashlib.sha256(encode(x)).hexdigest()
def read(p):return json.loads(p.read_bytes())
def pin(p,x,write):
    if write and not p.exists():
        with p.open('xb') as f:f.write(encode(x))
    check(p.read_bytes()==encode(x),p.name)
def git(t,*args):
    p=root/'repos'/t['repo'].replace('/','--')
    return subprocess.check_output(['git','-C',p,*args],env={'HOME':'/var/empty','PATH':os.environ['PATH']}).decode()
def source(t,rev):
    check(git(t,'remote','get-url','origin').strip()=='https://github.com/'+t['repo']+'.git','origin')
    raw=git(t,'show',rev+':'+t['path'])
    f,=[n for n in ast.parse(raw).body if isinstance(n,ast.FunctionDef) and n.name==t['name']]
    return ast.get_source_segment(raw,f)
def probe(code,xs):
    exe=Path(sys.executable).resolve()
    worker=home/'worker.py'
    check(not any(c in str(exe)+str(worker) for c in ('"','\\')),'path')
    profile='(version 1)(allow default)(deny network*)(deny file-write*)(deny process-fork)(deny file-read-data (subpath "/Users") (subpath "/Volumes") (subpath "/private/var"))(allow file-read-data (subpath "'+str(exe.parent.parent)+'") (literal "'+str(worker)+'"))'
    try:
        out=json.loads(subprocess.check_output(['/usr/bin/sandbox-exec','-p',profile,exe,'-ISB',worker],
            input=encode(dict(code=code,args=xs)),cwd='/',env={'HOME':'/var/empty','TZ':'UTC'},timeout=4,stderr=subprocess.DEVNULL))
        if isinstance(out,list) and len(out)==len(xs):return out
    except (ValueError,subprocess.SubprocessError):pass
def candidate(src,text):
    if not isinstance(text,str) or len(text)>12000:return
    text=text.strip()
    if text.startswith('```') and text.endswith('```'):text=text.partition('\n')[2][:-3].strip()
    try:
        node,=ast.parse(text).body
        old=ast.parse(src).body[0]
        if not isinstance(node,ast.FunctionDef) or node.name!=old.name or node.decorator_list:return
        if ast.dump(node.args)!=ast.dump(old.args) or ast.dump(node)==ast.dump(old):return
        for v in ast.walk(node):
            if isinstance(v,(ast.Import,ast.ImportFrom,ast.Global,ast.Nonlocal,ast.ClassDef)):return
            if isinstance(v,ast.Attribute) and v.attr.startswith('__'):return
            if isinstance(v,ast.Name) and v.id in ('globals','locals','vars','exec','eval','compile','__import__','open','input','breakpoint','getattr','setattr','sys','os'):return
        return text
    except (SyntaxError,ValueError,RecursionError):pass
