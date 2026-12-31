"""Three operator acquisition waves, two independent passes over downstream repositories."""
import concurrent.futures,difflib,fcntl,math,shutil,tempfile,time,uuid
from prepare import materialize,tasks
from workspace import extract,apply
from environment import *
node=Path(shutil.which('node')).resolve()
script=here/'operator.cjs'
cli=root/'cli/auto-harness-live.dll'
run=Path(os.environ.get('DOUGONG_AUTOPATCH_DIR',root/'study')).resolve()

def require(value,label):
    if not value:raise ValueError(label)
def read(path):return json.loads(path.read_bytes())
def pin(p,v,live):
    if live and not p.exists():
        with p.open('xb') as f:f.write(encode(v))
    require(encode(v)==p.read_bytes(),p)
def frozen():
    paths=[*here.glob('*.py'),script,here/'tasks.json',*cli.parent.glob('*.dll'),*cli.parent.glob('*.json'),node,exe]
    return {p.name:sha(p.read_bytes()) for p in sorted(paths)}
def request(key,mode,payload,live):
    path=run/(key+'.json')
    started=run/(key+'.start')
    if live and not path.exists():
        if not started.exists():
            config=read(Path.home()/'.dougong-desktop/provider-config.json')
            require(config['model']=='glm-5.3-flash' and config['protocol']=='anthropic' and config['apiKey'],'Provider drift')
            env=dict(os.environ,DOUGONG_PROVIDER_MODEL=config['model'],DOUGONG_PROVIDER_BASE=config['baseUrl'],
                DOUGONG_PROVIDER_KEY=config['apiKey'],DOUGONG_PROVIDER_PROTOCOL='anthropic')
            pin(started,dict(input=sha(encode(payload)),mode=mode,dispatch=uuid.uuid4().hex),True)
            t=time.monotonic()
            with tempfile.NamedTemporaryFile() as f:
                f.write(encode(payload));f.flush()
                try:
                    r=subprocess.run(['dotnet',cli,'repository-autopatch',mode,f.name],env=env,capture_output=True,timeout=200)
                    if r.returncode:response=dict(error='provider' if b'Exception' in r.stderr else 'host')
                    else:response=json.loads(r.stdout)
                except (ValueError,subprocess.SubprocessError):response=dict(error='incomplete')
            response['seconds']=time.monotonic()-t
        else:response=dict(error='interrupted')
        pin(path,dict(intent=read(started),response=response),True)
    item=read(path);intent=item['intent'];response=item['response']
    require(intent==read(started) and intent['mode']==mode and intent['input']==sha(encode(payload)),key)
    raw=response.get('text','').strip()
    if raw.startswith('```') and raw.endswith('```'):raw=raw.partition('\n')[2][:-3].strip()
    if response.get('stop')=='length':raw=''
    return raw,dict(**intent,key=key,response=sha(encode(response)),tokens=response.get('tokens'),
        seconds=response.get('seconds'),error=response.get('error'),stop=response.get('stop'))

def transform(program,source,tests):
    if not program or len(program)>7000:return []
    require(all('"' not in str(p) and '\\' not in str(p) for p in (node,script)),'Unsafe sandbox path')
    profile='(version 1)(allow default)(deny network*)(deny file-write*)(deny process-fork)(deny file-read-data (subpath "/Users") (subpath "/Volumes") (subpath "/private/var"))(allow file-read-data (subpath "'+str(node.parent.parent)+'") (literal "'+str(script)+'"))'
    try:
        result=subprocess.check_output(['/usr/bin/sandbox-exec','-p',profile,node,'--permission','--no-warnings',
            '--max-old-space-size=48','--allow-fs-read='+str(script),script],cwd='/',input=encode(dict(program=program,
            context=dict(source=source,tests=tests))),timeout=2,stderr=subprocess.DEVNULL,env={'TZ':'UTC','HOME':'/var/empty'})
        return json.loads(result).get('bodies',[])
    except (ValueError,subprocess.SubprocessError):return []

def probe(code,task,hidden=False):
    args=task[7][2:] if hidden else task[7][:2]
    try:
        response=sandbox('probe.py',[(code,task[3],args,task[2])])[0]
        if response:return [r[0] for r in response]
    except (ValueError,subprocess.SubprocessError):pass
    return [None]*len(args)

def trial(i,rep,reference,operators,live):
    key=f't{rep}-{i:02}'
    task=tasks[i]
    indexed,meta=materialize(task)
    require(meta==reference and meta['ranked'],key)
    sites=meta['ranked'][:4]
    context=dict(tests=meta['public'],sites=[dict(site=j,source=extract(indexed,s)) for j,s in enumerate(sites)])
    evidence=[];cache={};patches={}
    def attempt(j,body,origin):
        if type(j)!=int or not 0<=j<len(sites):return None
        site=sites[j];path=site['path']
        try:changed=apply(indexed,site,body)
        except (ValueError,SyntaxError,TypeError,RecursionError):return None
        h=sha(encode([path,changed]))
        if h not in cache:
            # Tests exercise the actual entry module. Never transplant an edit into another file.
            module=changed if path==task[2] else indexed[0][task[2]]
            outputs=probe(module,task)
            visible=encode(outputs)==encode(meta['expected'][:2])
            cache[h]=dict(site=j,outputs=outputs,visible=visible)
            patches[h]=(module,path,changed)
        evidence.append(dict(origin=origin,patch=h,site=j))
        return h
    def operate(program,origin):
        for j,site in enumerate(sites):
            for body in transform(program,extract(indexed,site),meta['public']):
                h=attempt(j,body,origin)
                if h and cache[h]['visible']:return h
        return None
    direct,b0=request(key+'-direct','direct',context,live)
    try:d=json.loads(direct)
    except ValueError:d=None
    first=attempt(d.get('site'),d.get('body'),'direct') if isinstance(d,dict) else None
    if first and cache[first]['visible']:feedback=dict(status='visible passed')
    elif first:feedback=dict(status='failed',attempt=d,actual=cache[first]['outputs'])
    else:feedback=dict(status='no valid edit')
    program,b1=request(key+'-operator','operator',dict(**context,prior=feedback),live)
    fresh=operate(program,'fresh')
    selections=dict(direct=first,fresh=fresh,retry=first if first and cache[first]['visible'] else fresh)
    # Replay the same repair and same fresh synthesis for each snapshot; no downstream feedback is retained.
    transfer=None;origin=None
    for generation,bank in enumerate(operators,1):
        for source_id,learned in bank:
            if transfer:break
            require(source_id<i,'Future task leakage')
            transfer=operate(learned,str(source_id))
            if transfer:origin=source_id
        selections['bank'+str(generation)]=transfer
        selections['g'+str(generation)]=transfer or selections['retry']
    # Bind every decision before running private examples, including all unselected proposals.
    pin(run/(key+'-choices.json'),dict(choices=selections,visible=cache,attempts=evidence),live)
    for h,(module,path,changed) in patches.items():
        rec=cache[h]
        actual=rec.pop('outputs')+probe(module,task,True)
        rec['bits']=[v is not None and encode(v)==encode(w) for v,w in zip(actual,meta['expected'],strict=True)]
        diff=''.join(difflib.unified_diff(indexed[0][path].splitlines(True),changed.splitlines(True),'a/'+path,'b/'+path))
        target=run/(key+'-'+h+'.diff')
        if live and not target.exists():target.write_bytes(diff.encode())
        require(target.read_bytes()==diff.encode(),'Patch drift')
        rec['diff']=sha(diff.encode())
    marks={arm:bool(h and all(cache[h]['bits'])) for arm,h in selections.items()}
    row=dict(index=i,repo=task[0],rep=rep,kind=task[4],rank=meta['rank'],files=meta['index']['files'],
             candidates=cache,attempts=evidence,origin=origin,choices=selections,marks=marks,operator=sha(program.encode()),bills=[b0,b1])
    pin(run/(key+'-result.json'),row,live)
    print(key,task[0],marks['direct'],marks['fresh'],origin,flush=True)
    return row,program

def total(rows):
    return {k:sum(r['marks'][k] for r in rows) for k in rows[0]['marks']}
def gate(train,rounds):
    held=sum(rounds,[])
    tests={}
    for arm in ('direct','retry','g1','g2'):
        units={}
        for r in held:
            units[r['repo']]=units.get(r['repo'],0)+int(r['marks']['g3'])-int(r['marks'][arm])
        w=sum(d>0 for d in units.values());l=sum(d<0 for d in units.values())
        p=sum(math.comb(w+l,j) for j in range(w,w+l+1))/2**(w+l)
        tests[arm]=dict(wins=w,losses=l,ties=len(units)-w-l,p=p,
            sustained=all(total(g)['g3']>total(g)[arm] for g in rounds))
    bills=[b for r in train+held for b in r['bills']]
    require(len(bills)==len({b['dispatch'] for b in bills})==102,'Dispatch count')
    metered=sum(bool(b['tokens'] and b['seconds']) for b in bills)
    costs={}
    for metric in ('tokens','seconds'):
        def cost(bb):return sum(b[metric] or 0 for b in bb)
        costs[metric]=dict(direct=cost(r['bills'][0] for r in held),
            retry=cost(b for r in held for b in r['bills']),g3=cost(bills))
    t=total(held)
    efficient=metered==len(bills) and all(t['g3']*c[a]>t[a]*c['g3'] for c in costs.values() for a in ('direct','retry'))
    eligible=efficient and t['g3']>t['g2']>t['g1'] and all(v['p']<=.0125 and not v['losses'] and v['sustained'] for v in tests.values())
    return dict(total=t,synthetic=total([r for r in held if r['kind']!='history']),
        history=total([r for r in held if r['kind']=='history']),tests=tests,costs=costs,metered=metered,
        efficient=efficient,eligible=eligible)
def main(action):
    require(action in ('seal','run','audit') and len(tasks)==len(set(t[0] for t in tasks))==33,'Shape')
    seal=run/'seal.json'
    if action=='seal':
        require(not seal.exists(),'Already sealed')
        refs=read(root/'reference.json')
        require(len(refs)==33 and all(t[0]==r['repo'] for t,r in zip(tasks,refs,strict=True)),'Fixtures')
        pin(seal,dict(frozen=frozen(),refs=refs),True)
        return
    data=read(seal);live=action=='run'
    banks=[];train=[];rounds=[]
    with concurrent.futures.ThreadPoolExecutor(4) as pool:
        def stage(start,count,rep=0):
            require(frozen()==data['frozen'],'Seal drift')
            return list(pool.map(lambda i:trial(i,rep,data['refs'][i],banks,live),range(start,start+count)))
        for start in (0,5,10):
            learning=stage(start,5)
            bank=[(r['index'],op) for r,op in learning if r['marks']['fresh']]
            train.extend(r for r,op in learning)
            banks.append(bank)
            pin(run/('wave-'+str(len(banks))+'.json'),[(i,sha(p.encode())) for i,p in bank],live)
            print('wave',len(banks),[i for i,p in bank],flush=True)
        for rep in range(2):
            for start in (15,20,25,30):
                group=[r for r,_ in stage(start,3 if start==30 else 5,rep)]
                rounds.append(group)
                print('held',start,rep,total(group),flush=True)
    require(frozen()==data['frozen'],'Final drift')
    report=dict(model='glm-5.3-flash',seal=sha(seal.read_bytes()),train=train,rounds=rounds,
        banks=[[i for i,_ in b] for b in banks],verdict=gate(train,rounds))
    pin(run/'report.json',report,live)
    print(report['verdict'])
if __name__=='__main__':
    os.umask(0o077)
    run.mkdir(parents=True,exist_ok=True)
    with (run/'lock').open('a') as lock:
        fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
        main(sys.argv[1])
