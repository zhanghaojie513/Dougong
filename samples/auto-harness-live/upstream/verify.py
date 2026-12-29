from pathlib import Path
import subprocess,sys,hashlib,json,os
here=Path(__file__).resolve().parent
def digest():return hashlib.sha256(b''.join((here/n).read_bytes() for n in ['verify.py','check.py','check.cjs','module.cjs','public_check.py'])).hexdigest()
def score(root,g):
 js=g['path'].endswith('.js')
 exe=Path(g['node'] if js else sys.executable).resolve()
 module=g['repo'] in ('dates','ramda','underscore')
 script=here/('module.cjs' if module else 'check.cjs' if js else 'check.py')
 if g.get('preserve') is True:script=here/'preserve.py'
 if 'public_api' in g:
  if js or g.get('preserve') or module:raise ValueError('Invalid public scoring scope')
  script=here/'public_check.py'
 allow=[str(exe.parent.parent),str(root),str(script)]
 if any('"' in s or '\\' in s for s in allow):raise ValueError('path')
 profile='(version 1)(allow default)(deny network*)(deny file-write*)(deny process-fork)(deny file-read-data (subpath "/Users"))(allow file-read-data '+''.join('(subpath "'+s+'")' for s in allow)+')'
 p=subprocess.run(['/usr/bin/sandbox-exec','-p',profile,exe,*(['--experimental-vm-modules','--no-warnings'] if module else [] if js else ['-IB']),script,g['path'],g.get('public_api',g['api'])],cwd=root,input=json.dumps(g['args']),text=True,capture_output=True,timeout=5,env={'TZ':'UTC','HOME':'/var/empty','PATH':'/usr/bin:/bin'})
 if p.returncode:raise ValueError(p.stderr[:600])
 return json.loads(p.stdout)
def bitmap(a,b):
 if len(a)!=len(b):raise ValueError('length')
 return [x==y and type(x)==type(y) for x,y in zip(a,b)]
if __name__=='__main__':
 if digest()!=sys.argv[1]:raise ValueError('checker drift')
 bits=[]
 for g in json.loads(Path(sys.argv[2]).read_bytes())[sys.argv[3]]['groups']:
  try:bits+=bitmap(score(Path.cwd(),g),g['after'])
  except ValueError as e:
   if not any(x in str(e) for x in ('SyntaxError','IndentationError','ReferenceError','NameError')):raise
   bits+=[False]*len(g['after'])
 print(json.dumps(bits));sys.exit(0 if all(bits) else 10)
