"""Whole-tree indexing and spectrum based localization, independent of fixture labels."""
import ast,collections,math,re,subprocess,io,tokenize,warnings
from environment import git,sha,encode
warnings.filterwarnings('ignore',category=SyntaxWarning)
def index(local,base,overlay):
    entries=git(local,'ls-tree','-rz',base).split(b'\0')
    files={}
    for e in entries:
        if not e:continue
        mode,kind,obj=e.split(b'\t',1)[0].split()
        path=e.split(b'\t',1)[1].decode('utf8','surrogateescape')
        if kind==b'blob' and mode.startswith(b'100') and path.endswith('.py'):files[path]=obj
    if not files or not set(overlay)<=files.keys():raise ValueError('Unknown overlay')
    data=io.BytesIO(subprocess.check_output(['git','-C',local,'cat-file','--batch'],input=b'\n'.join(files.values())+b'\n'))
    spans={};texts={};skipped=0
    for path,obj in files.items():
        key,kind,size=data.readline().split()
        if key!=obj or kind!=b'blob':raise ValueError('Tree drift')
        raw=data.read(int(size));data.read(1)
        try:
            if len(raw)>2_000_000:raise ValueError()
            if path in overlay:text=overlay[path]
            else:text=raw.decode(tokenize.detect_encoding(io.BytesIO(raw).readline)[0])
            # Index declarations before any runtime signal. Parse full syntax at covered sites.
            spans[path]=[m.start() for m in re.finditer(r'(?m)^[ \t]*(?:async[ \t]+)?def[ \t]+\w+',text)]
            texts[path]=text
        except (UnicodeError,ValueError,SyntaxError,LookupError):skipped+=1
    meta=dict(files=len(files),decoded=len(texts),definitions=sum(map(len,spans.values())),skipped=skipped,
              tree=sha(encode([(p,sha(s.encode())) for p,s in texts.items()])))
    return texts,spans,meta

def locate(indexed,coverage):
    texts,spans,_=indexed
    failed=sum(not ok for ok,_ in coverage)
    if not failed:return []
    ranked=[]
    for path in sorted(spans):
        if not spans[path] or not any(not ok and path in lines for ok,lines in coverage):continue
        for fn in ast.walk(ast.parse(texts[path])):
            if not isinstance(fn,(ast.FunctionDef,ast.AsyncFunctionDef)):continue
            covered=collections.defaultdict(lambda:[0,0])
            for ok,lines in coverage:
                for line in set(lines.get(path,[])):
                    if fn.lineno<=line<=fn.end_lineno:covered[line][int(ok)]+=1
            scores=[f/math.sqrt(failed*(f+p)) for f,p in covered.values() if f]
            if not scores:continue
            ranked.append(dict(path=path,name=fn.name,start=fn.lineno,end=fn.end_lineno,
                score=max(scores),mean=sum(scores)/len(scores),executed=len(scores)))
    return sorted(ranked,key=lambda r:(-r['score'],-r['mean'],-r['executed'],r['path'],r['start']))

def extract(indexed,site):
    return '\n'.join(indexed[0][site['path']].splitlines()[site['start']-1:site['end']])

def apply(indexed,site,body):
    if not isinstance(body,str) or not 0<len(body)<=6000:raise ValueError('size')
    original=extract(indexed,site)
    body=body.strip('\r\n')
    if original==body:raise ValueError('unchanged')
    before=ast.parse(original).body[0]
    tree=ast.parse(body)
    if len(tree.body)!=1 or not isinstance(tree.body[0],ast.FunctionDef):raise ValueError('boundary')
    after=tree.body[0]
    if after.decorator_list or after.name!=before.name or ast.dump(after.args)!=ast.dump(before.args) or ast.dump(before)==ast.dump(after):
        raise ValueError('signature or unchanged')
    if any(isinstance(n,(ast.Import,ast.ImportFrom,ast.Global,ast.Nonlocal)) for n in ast.walk(tree)):raise ValueError('external')
    lines=indexed[0][site['path']].splitlines(keepends=True)
    lines[site['start']-1:site['end']]=[body+'\n']
    changed=''.join(lines)
    ast.parse(changed)
    return changed
