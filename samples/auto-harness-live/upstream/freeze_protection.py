"""Discover pinned SDK preservation obligations and execute them on clean parent trees."""
import ast, hashlib, json, subprocess, sys, tempfile
from pathlib import Path
from verify import here, score
from freeze import root

def discover(folder):
    path=folder/'batch.json'
    digest=hashlib.sha256(path.read_bytes()).hexdigest()
    rows=subprocess.check_output(['dotnet',here.parent/'bin/Release/net11.0/auto-harness-live.dll',
        'repository-protection',path,digest,'14'],text=True)
    return {r['Id']:r['sites'] for r in map(json.loads,rows.splitlines())}

def attach(folder,inputs):
    manifest=folder/'batch.json'
    batch=json.loads(manifest.read_bytes())
    required=discover(folder)
    for t in batch['Tasks']:
        key=t['Id']
        plan=t['Plan']
        checks=[]
        with tempfile.TemporaryDirectory() as tmp:
            subprocess.run(['git','clone','--no-hardlinks','-q',plan['Repository'],tmp],check=True)
            tree=Path(tmp).resolve()
            for index,s in enumerate(required[key]):
                path=tree/s['Path']
                api=s['Name']
                if not any(getattr(n,'name',None)==api and n.lineno==s['Line']
                           for n in ast.parse(path.read_bytes()).body):
                    raise ValueError((key,s))
                args=inputs[key][s['Path']+'@'+str(s['Line'])+':'+api]
                if len(args)<2 or len(set(map(json.dumps,args)))!=len(args):
                    raise ValueError((key,s,'need distinct preservation inputs'))
                case=dict(repo=s['Path'].split('/')[0],path=s['Path'],api=api,args=args,preserve=True)
                print(key,api,flush=True)
                expected=score(tree,case)
                if len(expected)!=len(args) or any(str(x).startswith('!') for x in expected):
                    raise ValueError((key,s,expected))
                case['expected']=expected
                checks.append(dict(Name=f'preserve-{index}',Protects=s,Executable=str(Path(sys.executable).resolve()),
                    TimeoutSeconds=15,Arguments=['-IB',str(here/'preflight.py'),'smoke',json.dumps(case,allow_nan=False)]))
        plan['NonTargetChecks']=checks
        print(key,len(checks),'protected')
    manifest.write_text(json.dumps(batch,indent=2))

if __name__=='__main__':
    folder=root/('study-'+sys.argv[1])
    if len(sys.argv)==2:
        print(json.dumps(discover(folder),indent=2))
    else:
        attach(folder,json.loads(Path(sys.argv[2]).read_bytes()))
