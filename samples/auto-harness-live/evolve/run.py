"""Prequential induction and feedback, then two disjoint, repeated held cohorts."""
import fcntl, hashlib, json, math, os, subprocess, sys, time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from prepare import base, source, here, dll, sha, write, git, tasks
sys.path.insert(0,str(here.parent))
from run_paired import attempt
from score_ablation import collect, passed, read, require

study=base/'study'
binary=base/'host/src/DougongDesktop.AgentHost/bin/Release/net11.0'
host=binary/'DougongDesktop.AgentHost.dll'
model='glm-5.3-flash'
orders=('cfa','fac','acf','afc','caf','fca')
labels=dict(c='cold',f='frozen',a='adaptive')

def frozen():
    files=[*here.glob('*.py'),here.parent/'score_ablation.py',here.parent/'run_paired.py',
           study/'batch.json',study/'reference.json',*dll.parent.glob('*.dll'),*dll.parent.glob('*.json'),
           *binary.glob('*.dll'),*binary.glob('*.json'),base/'host/src/DougongDesktop.Framework/ChatEvolution.cs']
    deps=source/'deps'
    tree=hashlib.sha256()
    for p in sorted(deps.rglob('*')):
        if p.is_file():
            tree.update(str(p.relative_to(deps)).encode()+b'\0'+sha(p).encode())
    return dict(deps=tree.hexdigest(),files={str(p):sha(p) for p in files})

def pin(path,value,live):
    if live and not path.exists():
        with path.open('x') as f:json.dump(value,f,indent=2)
    require(read(path)==value,path)

def provider():
    cfg=read(Path.home()/'.dougong-desktop/provider-config.json')
    require(cfg['model']==model and cfg['protocol']=='anthropic' and cfg['apiKey'],'Provider drift')
    return dict(os.environ,DOUGONG_PROVIDER_MODEL=model,DOUGONG_PROVIDER_PROTOCOL=cfg['protocol'],
        DOUGONG_PROVIDER_BASE=cfg['baseUrl'],DOUGONG_PROVIDER_KEY=cfg['apiKey'])

def stage(name,indices,policies,live,seen,repeat=0):
    require(frozen()==read(base/'seal.json'),'Inputs changed')
    data=read(study/'batch.json')
    refs=read(study/'reference.json')
    jobs=[data['Tasks'][i-1] for i in indices]
    def trial(pair):
        i,job=pair
        key=job['Id']
        tree=job['Plan']['Repository']
        require(git(tree,'rev-parse','HEAD')==job['Plan']['BaseCommit'] and not git(tree,'status','--porcelain'),tree)
        g,=refs[key]['groups']
        require(g['base']==job['Plan']['BaseCommit'] and g['fix']==tasks[i-1][1] and g['upstream']==tasks[i-1][0],key)
        order=''.join(c for c in orders[(i-1+3*repeat)%6] if c in policies)
        arms={}
        for c in order:
            policy=policies[c]
            root=base/name/key/labels[c]
            arm='cold' if c=='c' else 'strategy'
            workspace=root/arm
            if live:(workspace/'wall').mkdir(parents=True,exist_ok=True)
            batch=root/'batch.json'
            pin(batch,dict(Tasks=[job],Experience=[],Policy=policy),live)
            pin(root/'reference.json',{key:refs[key]},live)
            digest=sha(batch).upper()
            if live:
                env=dict(provider(),HOME=str(workspace),DOTNET_CLI_HOME=str(workspace),
                    DOUGONG_SESSION_DIR=str(workspace/'.dougong-desktop/sessions'),DOUGONG_CHAT_QUALITY='1',
                    DOUGONG_REPOSITORY_BATCH=str(batch),DOUGONG_REPOSITORY_SHA256=digest,
                    DOUGONG_HARNESS_CAPTURE='1',DOUGONG_ABLATION_ARM=arm)
                attempt(workspace,host,env,digest,key,c!='c')
            row=collect(root,batch,key,arm,policy['Commits'] if policy else [],set(),set())
            require(row and 'dispatch' in row,(name,key,c,row))
            mode='cold' if c=='c' else 'memory'
            role='baseline' if c=='c' else 'candidate'
            folder,=workspace.glob(f'.dougong-desktop/auto-harness/service/*/repository-{mode}/{digest}/{key}/{role}')
            exp=read(folder/'exposure-1.json')
            require(not exp['suggestion'] and (row['source']==row['prompt'])==(c=='c'),key)
            if policy:
                require(json.loads(exp['advice'].split('): ',1)[1])==policy['Advice'],key)
            if name in ('learn','feedback') and 'tokens' in row and not row['hostError']:
                if passed(row) and c=='c':
                    lesson=json.loads(subprocess.check_output(['dotnet',dll,'repository-learn',batch,digest,folder.parents[2],key]))
                    require(lesson['After']==row['bits'] and lesson['Before']==refs[key]['before'] and
                            hashlib.sha256(lesson['Change'].encode()).hexdigest().upper()==row['patch'],key)
                edits=read(folder/'request-1.json')['edits']
                row['observedEdits']=json.dumps(edits,ensure_ascii=True)[:3500]
            arms[c]=row
        for field in ('source','system','schema','rank'):
            require(len({r[field] for r in arms.values()})==1,(name,key,field))
        budgets=[r['budget'] for r in arms.values() if 'budget' in r]
        require(all(r.get('interruption') or 'budget' in r for r in arms.values()) and
                all(b==budgets[0] for b in budgets),key)
        return dict(id=key,repo=g['upstream'],base=g['base'],fix=g['fix'],order=order,arms=arms)
    with ThreadPoolExecutor(3) as pool:
        rows=list(pool.map(trial,zip(indices,jobs,strict=True)))
    for row in rows:
        for r in row['arms'].values():
            require(r['dispatch'] not in seen,'Repeated dispatch')
            seen.add(r['dispatch'])
    pin(base/(name+'.json'),rows,live)
    print(name,totals(rows),flush=True)
    return rows

def induce(name,rows,parent,live):
    jobs={t['Id']:t for t in read(study/'batch.json')['Tasks']}
    observations=[]
    for row in rows:
        for c,r in row['arms'].items():
            if 'observedEdits' not in r or r.get('failure')=='model':continue
            if parent is None and not passed(r):continue
            observations.append(dict(Dispatch=r['dispatch'],Commit=row['base'],Problem=jobs[row['id']]['Problem'],
                Edits=r['observedEdits'],Passed=passed(r),Outcome='passed' if passed(r) else
                (r.get('rejection') or r.get('unscored') or r.get('failure') or 'behavior mismatch')[:400],
                Policy=parent['digest'] if c=='f' else None))
    if parent and not any(r['Policy'] and not r['Passed'] for r in observations):return parent
    inputs=base/(name+'-input.json')
    pin(inputs,dict(observations=observations,parent=parent['policy'] if parent else None),live)
    result=base/(name+'-output.json')
    if live and not result.exists():
        with (base/(name+'.start')).open('x') as f:f.write(sha(inputs))
        start=time.monotonic()
        raw=subprocess.check_output(['dotnet',dll,'repository-induce',inputs],env=provider(),timeout=150)
        data=json.loads(raw)
        data.update(seconds=time.monotonic()-start,input=sha(inputs))
        pin(result,data,True)
    data=read(result)
    require(data['input']==sha(inputs)==(base/(name+'.start')).read_text() and data['usage']['Tokens']>0,name)
    require(data['policy']['Parent']==(parent['digest'] if parent else None),name)
    require(data['policy']['Commits']==list(dict.fromkeys((parent['policy']['Commits'] if parent else [])+
        [r['Commit'] for r in observations])),name)
    print(name,data['digest'],data['usage'],flush=True)
    return data

def totals(rows):
    out={}
    for c in rows[0]['arms']:
        rr=[row['arms'][c] for row in rows]
        out[c]=dict(passed=sum(map(passed,rr)),n=len(rr),scored=sum('bits' in r for r in rr),
            tokens=sum(r.get('tokens',0) for r in rr),metered=sum('tokens' in r for r in rr),
            seconds=round(sum(r['seconds'] for r in rr),4))
    return out

def gate(groups,learning):
    total=totals(sum(groups,[]))
    comparisons={}
    for control in 'cf':
        deltas={}
        for group in groups:
            for row in group:
                repo=row['repo']
                deltas[repo]=deltas.get(repo,0)+int(passed(row['arms']['a']))-int(passed(row['arms'][control]))
        w=sum(v>0 for v in deltas.values())
        l=sum(v<0 for v in deltas.values())
        p=sum(math.comb(w+l,i) for i in range(w,w+l+1))/2**(w+l)
        comparisons[control]=dict(wins=w,losses=l,ties=len(deltas)-w-l,p=p,
            sustained=all(totals(g)['a']['passed']>totals(g)[control]['passed'] for g in groups))
    a=total['a']
    complete=all(t['metered']==t['n'] for t in total.values()) and learning['complete']
    efficient=complete and all(a['passed']*total[c][m]>total[c]['passed']*(a[m]+learning[m])
        for c in 'cf' for m in ('tokens','seconds'))
    eligible=efficient and all(v['p']<=.025 and not v['losses'] and v['sustained'] for v in comparisons.values())
    return dict(total=total,training=learning,comparisons=comparisons,efficient=efficient,eligible=eligible)

def main(action):
    require(action in ('seal','run','audit'),action)
    require(len(tasks)==len(set(t[0] for t in tasks))==16 and
            sha(binary/'Dougong.Evolution.dll')==sha(dll.parent/'Dougong.Evolution.dll'),'Cohort or SDK drift')
    pin(base/'seal.json',frozen(),action=='seal')
    if action=='seal':return
    live=action=='run'
    seen=set()
    learn=stage('learn',range(1,5),dict(c=None),live,seen)
    initial=induce('initial',learn,None,live)
    feedback=stage('feedback',range(5,9),dict(c=None,f=initial['policy']),live,seen)
    revised=induce('revision',feedback,initial,live)
    policies=dict(c=None,f=initial['policy'],a=revised['policy'])
    groups=[stage(f'held-{k}-{r}',range(9+4*k,13+4*k),policies,live,seen,r) for r in range(2) for k in range(2)]
    require(len(seen)==60 and frozen()==read(base/'seal.json'),'Final evidence drift')
    train=[*totals(learn).values(),*totals(feedback).values()]
    planners=[initial]+([revised] if revised!=initial else [])
    learning=dict(complete=all(t['metered']==t['n'] for t in train),
        tokens=sum(t['tokens'] for t in train)+sum(t['usage']['Tokens'] for t in planners),
        seconds=sum(t['seconds'] for t in train)+sum(t['seconds'] for t in planners))
    result=dict(model=model,seal=sha(base/'seal.json'),learning=totals(learn),feedback=totals(feedback),
        rounds=list(map(totals,groups)),planners=planners,verdict=gate(groups,learning))
    pin(base/'result.json',result,live)
    print(result['verdict'])

if __name__=='__main__':
    os.umask(0o077)
    with (base/'scheduler.lock').open('a') as lock:
        fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
        main(sys.argv[1])
