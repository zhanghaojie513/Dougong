"""One acquisition pass then a locked, interleaved three-arm transfer experiment."""
import fcntl, hashlib, json, os, subprocess, sys
from pathlib import Path
from prepare import base, source, here, dll, inspect, sha, write, git
sys.path.insert(0,str(here.parent))
from run_paired import attempt
from score_ablation import collect, passed, read, require, summarize

binary=base/'host/src/DougongDesktop.AgentHost/bin/Release/net11.0'
host=binary/'DougongDesktop.AgentHost.dll'
learn=base/'learn'
test=base/'test'
model='glm-5.3-flash'
orders=('csa','sac','acs','asc','cas','sca')
arms=dict(c='cold',s='summary',a='strategy')

def frozen():
    files=[*here.glob('*.py'),here/'host.sh',here.parent/'score_ablation.py',here.parent/'run_paired.py',
           here.parent/'upstream/embed.swift',dll,*binary.glob('*.dll'),*binary.glob('*.json'),
           base/'host/src/DougongDesktop.Framework/ChatEvolution.cs',source/'deps/mypy_extensions.py',
           source/'deps/isort-0.0.0.dist-info/METADATA']
    for root in [learn,test]:
        files.extend([root/'batch.json',root/'reference.json'])
    return {str(p):sha(p) for p in files}

def verify():
    require(read(base/'seal.json')==frozen(),'Frozen code or tasks changed')
    require(sha(binary/'Dougong.Evolution.dll')==sha(dll.parent/'Dougong.Evolution.dll'),'SDK drift')

def dispatch(root,batch,key,arm):
    verify()
    job,=[t for t in read(batch)['Tasks'] if t['Id']==key]
    tree=job['Plan']['Repository']
    require(git(tree,'rev-parse','HEAD')==job['Plan']['BaseCommit'] and not git(tree,'status','--porcelain'),tree)
    workspace=root/arm
    (workspace/'wall').mkdir(parents=True,exist_ok=True)
    cfg=read(Path.home()/'.dougong-desktop/provider-config.json')
    require(cfg['model']==model and cfg['protocol']=='anthropic' and cfg['apiKey'],'Provider drift')
    pin=sha(batch).upper()
    env=dict(os.environ,HOME=str(workspace),DOTNET_CLI_HOME=str(workspace),
        DOUGONG_SESSION_DIR=str(workspace/'.dougong-desktop/sessions'),DOUGONG_PROVIDER_MODEL=model,
        DOUGONG_PROVIDER_PROTOCOL=cfg['protocol'],DOUGONG_PROVIDER_BASE=cfg['baseUrl'],
        DOUGONG_PROVIDER_KEY=cfg['apiKey'],DOUGONG_CHAT_QUALITY='1',DOUGONG_REPOSITORY_BATCH=str(batch),
        DOUGONG_REPOSITORY_SHA256=pin,DOUGONG_HARNESS_CAPTURE='1',DOUGONG_ABLATION_ARM=arm)
    print(arm,key,flush=True)
    attempt(workspace,host,env,pin,key,arm!='cold')

def acquire():
    batch=learn/'batch.json'
    seen=set()
    evidence=set()
    lessons=[]
    runs=[]
    for job in read(batch)['Tasks']:
        key=job['Id']
        row=collect(learn,batch,key,'cold',[],seen,evidence)
        require(row is not None,key)
        runs.append(dict(id=key,**row))
        if not passed(row):continue
        folder,=(learn/'cold').glob(f'.dougong-desktop/auto-harness/service/*/repository-cold/{sha(batch).upper()}/{key}/baseline')
        # The SDK independently checks the dispatch, plan, patch and behavior logs.
        lesson=json.loads(subprocess.check_output(['dotnet',dll,'repository-learn',batch,sha(batch),folder.parents[2],key]))
        require(lesson['After']==row['bits'] and lesson['Before']==read(batch.parent/'reference.json')[key]['before']
                and hashlib.sha256(lesson['Change'].encode()).hexdigest().upper()==row['patch'],key)
        lessons.append(lesson)
    return lessons,runs

def transfer(lessons):
    target=test/'transfer.json'
    data=read(test/'batch.json')
    data['Experience']=lessons
    if lessons:
        texts=[t['Problem'] for t in data['Tasks']]+[h['Summary'] for h in lessons]
        vec=json.loads(subprocess.check_output(['swift',here.parent/'upstream/embed.swift'],input=json.dumps(texts).encode()))
        vec['Vectors']={hashlib.sha256(t.encode()).hexdigest().upper():v for t,v in zip(texts,vec['Vectors'],strict=True)}
        data['Semantics']=vec
    if target.exists():require(read(target)==data,'Learned manifest drift')
    else:write(target,data)
    preview=inspect(target,'preview')
    print('preview',[(r['Id'],len(r['selected']),'apply_strategy' in r['advice']) for r in preview],flush=True)
    return target,preview

def verify_inputs(row):
    key=row['id']
    for field in ('source','system','schema'):
        require(row['cold'][field]==row['summary'][field]==row['strategy'][field],(key,field))
    budgets=[]
    for arm in ('cold','summary','strategy'):
        r=row[arm]
        if 'budget' in r:
            budgets.append(r['budget'])
        else:
            require(r.get('interruption') and r.get('tokens') is None and
                    r['interruption']['tokens'] is None,(key,arm))
    require(budgets and all(b==budgets[0] for b in budgets),key)
    require(row['cold']['source']==row['cold']['prompt'],key)
    if not row['strategy']['lessons']:
        require(row['cold']['prompt']==row['summary']['prompt']==row['strategy']['prompt'],key)
    elif row['strategy']['strategyGenerated']:
        require(row['strategy']['prompt']!=row['summary']['prompt'],key)

def score(batch,preview,runs):
    seen={r['dispatch'] for r in runs if 'dispatch' in r}
    evidence=set()
    rows=[]
    for i,expected in enumerate(preview):
        key=expected['Id']
        g,=read(test/'reference.json')[key]['groups']
        row=dict(id=key,repo=g['repo'],api=g['api'],fix=g['fix'])
        end=0
        for c in orders[i%6]:
            arm=arms[c]
            r=collect(test,batch,key,arm,expected['selected'],seen,evidence)
            require(r and r['start']>=end,key)
            end=r['end']
            row[arm]=r
        verify_inputs(row)
        rows.append(row)
    result=summarize(rows[:10])
    result['newRepositories']=summarize(rows[10:])
    result.update(model=model,acquisition=runs,seal=sha(base/'seal.json'),batch=sha(batch))
    output=base/'results.json'
    if output.exists(): require(result==read(output),'Scored result drift')
    else: write(output,result)
    print(result['totals'],result['experienceFunnel'],flush=True)

def main(action):
    require(action in ('seal','run','audit'),'Use seal, run or audit')
    if action=='seal':
        with (base/'seal.json').open('x') as handle:json.dump(frozen(),handle,indent=2)
    verify()
    if action=='seal':return
    if action=='run':
        for job in read(learn/'batch.json')['Tasks']:
            dispatch(learn,learn/'batch.json',job['Id'],'cold')
    lessons,runs=acquire()
    print('accepted',len(lessons),flush=True)
    batch,preview=transfer(lessons)
    pin=sha(batch)
    if action=='run':
        for i,row in enumerate(preview):
            for c in orders[i%6]:
                require(sha(batch)==pin,'Learning phase must remain frozen')
                dispatch(test,batch,row['Id'],arms[c])
    score(batch,preview,runs)

if __name__=='__main__':
    os.umask(0o077)
    with (base/'scheduler.lock').open('a') as lock:
        fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
        main(sys.argv[1])
