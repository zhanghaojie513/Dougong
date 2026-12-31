import hashlib,json,sys,subprocess,os
from pathlib import Path
here=Path(__file__).resolve().parent
root=here.parents[2]/'artifacts/transfer43'
repo_root=root/'repos'
exe=Path(sys.executable).resolve()
def encode(data):return json.dumps(data,ensure_ascii=True,sort_keys=True,separators=(',',':'),allow_nan=False).encode()
def sha(raw):return hashlib.sha256(raw).hexdigest()
def git(repo,*args):return subprocess.check_output(['git','-C',repo,*args])
def sandbox(script,data,timeout=6):
    script=here/script
    if any('"' in str(p) or '\\' in str(p) for p in (script,exe)):raise ValueError('path')
    profile='(version 1)(allow default)(deny network*)(deny file-write*)(deny process-fork)(deny file-read-data (subpath "/Users") (subpath "/Volumes") (subpath "/private/var"))(allow file-read-data (subpath "'+str(exe.parent.parent)+'") (literal "'+str(script)+'"))'
    return json.loads(subprocess.check_output(['/usr/bin/sandbox-exec','-p',profile,exe,'-IB',script],cwd='/',
        input=encode(data),timeout=timeout,env={'TZ':'UTC','HOME':'/var/empty'},stderr=subprocess.DEVNULL))
def repo(name):return repo_root/name.replace('/','--')
