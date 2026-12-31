"""Freeze full upstream trees, private differential oracles and declaration controls."""
import hashlib, json, os, subprocess, sys, tempfile
from pathlib import Path
from check import observe, bits, signature, here
from tasks import tasks
source=Path('artifacts/transfer40').resolve()
base=Path(os.environ.get('DOUGONG_TRANSFER_ROOT','artifacts/transfer-next')).resolve()
dll=base/'cli/auto-harness-live.dll'
def sha(path): return hashlib.sha256(path.read_bytes()).hexdigest()
def git(root,*args):
    return subprocess.check_output(['git','-C',root,*args],text=True).strip()
def write(path,data): path.write_text(json.dumps(data,indent=2)+'\n')
def inspect(batch,mode):
    count=len(json.loads(batch.read_bytes())['Tasks'])
    raw=subprocess.check_output(['dotnet',dll,'repository-'+mode,batch,sha(batch),str(count)],text=True)
    return [json.loads(l) for l in raw.splitlines() if l.startswith('{')]

def pin(path,repo,commit):
    if not path.exists():
        path.mkdir()
        git(path,'init','-q')
        git(path,'fetch','-q','--depth=1',str(repo),commit)
        git(path,'checkout','-q','-B','fixture',commit)
    if git(path,'rev-parse','HEAD')!=commit or git(path,'status','--porcelain'): raise ValueError(path)

def prepare():
    if (base/'seal.json').exists(): raise ValueError('Already frozen')
    (source/'repos').mkdir(parents=True,exist_ok=True)
    if len(set(t[0].split('/')[1] for t in tasks))!=len(tasks): raise ValueError('Repository overlap')
    for folder,group in [('learn',tasks[:2]),('test',tasks[2:])]:
        home=base/folder
        home.mkdir(parents=True,exist_ok=True)
        ref=home/'reference.json'
        batch=home/'batch.json'
        jobs=[]
        refs={}
        for i,(upstream,revision,api,problem,args,smoke) in enumerate(group,1):
            key='issue-'+str(i)
            name=upstream.split('/')[1]
            repo=source/'repos'/name
            if not repo.exists():
                subprocess.run(['git','clone','--no-checkout','https://github.com/'+upstream+'.git',repo],check=True)
            if git(repo,'remote','get-url','origin')!='https://github.com/'+upstream+'.git': raise ValueError(name)
            fix=git(repo,'rev-parse',revision)
            parent=git(repo,'rev-parse',fix+'^')
            tree=home/key
            pin(tree,repo,parent)
            path,=[p for p in git(repo,'diff','--name-only',parent,fix).splitlines() if p.endswith('.py') and (tree/p).is_file()
                   and any(l.startswith(('def '+api+'(', 'class '+api+':','class '+api+'(')) for l in (tree/p).read_text().splitlines())]
            before=observe(tree,name,args)
            preserved=observe(tree,name,smoke)
            with tempfile.TemporaryDirectory() as tmp:
                fixed=Path(tmp).resolve()/'fixed'
                pin(fixed,repo,fix)
                after=observe(fixed,name,args)
                if preserved!=observe(fixed,name,smoke) or any(str(x).startswith('!') for x in preserved): raise ValueError(name)
            baseline=bits(before,after)
            if not any(baseline) or all(baseline) or any(x in args for x in smoke): raise ValueError(name)
            refs[key]=dict(before=baseline,groups=[dict(repo=name,upstream=upstream,base=parent,fix=fix,path=path,api=api,
                before=before,after=after,smoke=smoke,preserved=preserved,args=args)])
            jobs.append(dict(Id=key,Problem=problem,Locations={},Upstream=True,SymptomOnly=True,
                Plan=dict(Repository=str(tree),BaseCommit=parent,AllowedFiles=[])))
        write(ref,refs)
        for job in jobs:
            def command(label,mode,*extra):
                return dict(Name=label,Executable=str(Path(sys.executable).resolve()),TimeoutSeconds=15,
                    Arguments=['-IB',str(here/'check.py'),str(ref),sha(ref),job['Id'],mode,*extra])
            job['Plan']['Checks']=[dict(command('behavior','behavior'),BaselineExpectedExitCode=10)]
            job['Plan']['PreflightChecks']=[command('smoke','smoke')]
        data=dict(Tasks=jobs,Experience=[])
        write(batch,data)
        for job,row in zip(jobs,inspect(batch,'protection'),strict=True):
            if job['Id']!=row['Id']: raise ValueError('Mismatched declaration checks')
            checks=[]
            for i,site in enumerate(row['sites']):
                root=Path(job['Plan']['Repository'])
                checks.append(dict(command('guard-'+str(i),'smoke',json.dumps(site),signature(root,site)),Protects=site))
            job['Plan']['NonTargetChecks']=checks
            print(folder,job['Id'],refs[job['Id']]['groups'][0]['api'],[s['Name'] for s in row['sites']],flush=True)
        write(batch,data)
        inspect(batch,'preview')

if __name__=='__main__': prepare()
