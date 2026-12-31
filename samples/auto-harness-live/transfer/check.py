"""Trusted comparison outside sandbox. The repository never receives expected outputs."""
import ast, hashlib, json, subprocess, sys
from pathlib import Path
here=Path(__file__).resolve().parent

def observe(root,repo,args):
    exe=Path(sys.executable).resolve()
    script=here/'probe.py'
    allowed=[exe.parent.parent,root,script,here.parents[2]/'artifacts/transfer40/deps']
    if any('"' in str(p) or '\\' in str(p) for p in allowed): raise ValueError('Invalid path')
    profile='(version 1)(allow default)(deny network*)(deny file-write*)(deny process-fork)(deny file-read-data (subpath "/Users") (subpath "/Volumes"))(allow file-read-data '+''.join('(subpath "'+str(p)+'")' for p in allowed)+')'
    result=subprocess.run(['/usr/bin/sandbox-exec','-p',profile,exe,'-IB',script,repo],cwd=root,
        text=True,capture_output=True,input=json.dumps(args),timeout=8,env={'TZ':'UTC','HOME':'/var/empty','PATH':'/usr/bin:/bin'})
    if result.returncode: raise RuntimeError(result.stderr[:750])
    values=json.loads(result.stdout)
    if len(values)!=len(args): raise ValueError('Missing results')
    return values

def bits(actual,expected):
    return [json.dumps(a,sort_keys=True)==json.dumps(b,sort_keys=True) for a,b in zip(actual,expected,strict=True)]

def signature(root,site):
    nodes=ast.parse((root/site['Path']).read_bytes()).body
    node,=[n for n in nodes if getattr(n,'name',None)==site['Name']]
    return hashlib.sha256(ast.dump(node).encode()).hexdigest()

if __name__=='__main__':
    path,pin,key,mode,*extra=sys.argv[1:]
    raw=Path(path).read_bytes()
    if hashlib.sha256(raw).hexdigest()!=pin: raise ValueError('Reference drift')
    g=json.loads(raw)[key]['groups'][0]
    root=Path.cwd()
    if extra:
        site=json.loads(extra[0])
        if site['Name']!=g['api'] or site['Path']!=g['path']:
            if signature(root,site)!=extra[1]: raise ValueError('Unrelated declaration changed')
    args,expected=(g['args'],g['after']) if mode=='behavior' else (g['smoke'],g['preserved'])
    result=bits(observe(root,g['repo'],args),expected)
    print(json.dumps(result))
    sys.exit(0 if all(result) else 10)
