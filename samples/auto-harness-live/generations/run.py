"""Three prequential learning phases and six locked downstream comparisons."""
import fcntl,math,time,tempfile,uuid
from concurrent.futures import ThreadPoolExecutor
from fixtures import here,root,node,sha,json,os,subprocess,Path,cases,fixture,execute,source
cli=root/'cli/auto-harness-live.dll'
run=Path(os.environ.get('DOUGONG_GENERATION_DIR',root/'study')).resolve()
def read(p):return json.loads(p.read_bytes())
def encode(x):return json.dumps(x,separators=(',',':'),ensure_ascii=False,allow_nan=False).encode()
def digest(x):return sha(encode(x))
def require(check,msg):
    if not check:raise ValueError(msg)
def record(p,v,live):
    if live and not p.exists():
        with p.open('xb') as f:f.write(encode(v))
    require(p.read_bytes()==encode(v),p)
def freeze():
    files=[*here.glob('*.py'),here/'probe.cjs',*cli.parent.glob('*.dll'),*cli.parent.glob('*.json')]
    return dict(files={p.name:sha(p.read_bytes()) for p in sorted(files)},node=sha(node.read_bytes()))
def invoke(mode,data,env=None):
    with tempfile.NamedTemporaryFile() as f:
        f.write(encode(data));f.flush()
        raw=subprocess.check_output(['dotnet',cli,'repository-generation',mode,f.name],env=env,timeout=210)
        return json.loads(raw)

def request(key,mode,data,live):
    receipt=run/(key+'.json')
    start=run/(key+'.start')
    if live and not receipt.exists():
        cfg=read(Path.home()/'.dougong-desktop/provider-config.json')
        require(cfg['protocol']=='anthropic' and cfg['model']=='glm-5.3-flash' and cfg['apiKey'],'Provider drift')
        env=dict(os.environ,DOUGONG_PROVIDER_MODEL=cfg['model'],DOUGONG_PROVIDER_PROTOCOL=cfg['protocol'],
                 DOUGONG_PROVIDER_BASE=cfg['baseUrl'],DOUGONG_PROVIDER_KEY=cfg['apiKey'])
        intent=dict(dispatch=uuid.uuid4().hex,mode=mode,input=digest(data))
        if not start.exists():
            with start.open('xb') as f:f.write(encode(intent))
            t=time.monotonic()
            try:result=invoke(mode,data,env)
            except (subprocess.SubprocessError,ValueError) as e:result=dict(error=type(e).__name__)
            result['seconds']=time.monotonic()-t
        else:result=dict(error='Interrupted')
        record(receipt,dict(intent=read(start),result=result),True)
    item=read(receipt)
    intent=item['intent']
    require(intent==read(start) and intent['input']==digest(data) and intent['mode']==mode,key)
    result=item['result']
    bill=dict(key=key,dispatch=intent['dispatch'],tokens=result.get('tokens'),seconds=result.get('seconds'),
              response=digest(result),error=result.get('error'))
    text=result.get('text','').strip()
    if text.startswith('```') and text.endswith('```'):text=text.partition('\n')[2][:-3]
    try:value=json.loads(text) if result.get('stop')!='length' else []
    except ValueError:value=[]
    return (value if isinstance(value,list) else []),bill

def normalized(edits,lines):
    require(1<=len(edits)<=4,'count')
    result=[]
    for e in edits:
        require(isinstance(e,dict) and set(e)=={'start','end','text'},'shape')
        a,b,s=e['start'],e['end'],e['text']
        require(type(a)==type(b)==int and 1<=a<=b<=len(lines) and b-a<16,'range')
        require(isinstance(s,str) and len(s.encode())<=2048 and s.count('\n')<24 and '\r' not in s and '\0' not in s,'size')
        require(s!='\n'.join(lines[a-1:b]),'unchanged')
        result.append((a,b,s))
    result.sort()
    require(all(x[1]<y[0] for x,y in zip(result,result[1:])),'overlap')
    return result

def patch(lines,hunks):
    changed=lines.copy()
    for a,b,text in reversed(hunks):changed[a-1:b]=text.split('\n') if text else []
    return '\n'.join(changed)

def variants(proposals):
    for k,v in enumerate(proposals):
        if v:yield 'original',v,k,None
    for k,v in enumerate(proposals):
        if len(v)>1:
            for j in range(len(v)):
                yield 'drop',v[:j]+v[j+1:],k,j
    if all(proposals):
        union=sorted(set(proposals[0]+proposals[1]))
        if all(a[1]<b[0] for a,b in zip(union,union[1:])) and union not in proposals:
            yield 'merge',union,None,None

def outcomes(out,expected):
    # Private timeouts invalidate the score, never the two public selection features.
    public=[digest(x)==digest(y) for x,y in zip(out[:2],expected[:2],strict=True)]
    bits=None if None in out else [digest(x)==digest(y) for x,y in zip(out,expected,strict=True)]
    return public,bits

def trial(args):
    i,rep,live,fixture_data=args
    case=cases[i]
    repo,fix,path,issue,call,xs=case
    before,_=source(case)
    require(fixture_data['original']==sha(before.encode()),repo)
    lines=before.split('\n')
    key=f'r{rep}-{i:02}'
    pool=[];bills=[];failures=[]
    for j,approach in enumerate(['Prefer the smallest local correction.','Independently derive a robust correction from the contract.']):
        data=dict(issue=issue,approach=approach,module=path,source='\n'.join(f'{n}|{v}' for n,v in enumerate(lines,1)),
                  call=call,examples=list(zip(xs[:2],fixture_data['expected'][:2])))
        edits,bill=request(key+'-'+str(j),'repair',data,live)
        bills.append(bill)
        try:pool.append(normalized(edits,lines));failures.append(None)
        except (ValueError,TypeError) as e:pool.append([]);failures.append(str(e))
    options=[];effects=[];observed={}
    for form,hunks,k,j in variants(pool):
        code=patch(lines,hunks)
        h=sha(code.encode())
        if h not in observed:
            out=[execute(code,call,x) for x in xs]
            observed[h]=outcomes(out,fixture_data['expected'])
        visible,bits=observed[h]
        features=dict(Form=form,Repro=int(visible[0]),Control=int(visible[1]),
            Hunks=len(hunks),Lines=sum(max(b-a+1,s.count('\n')+1) for a,b,s in hunks),
            Bytes=sum(len(s.encode()) for a,b,s in hunks),Order=len(options))
        options.append(dict(features=features,origin=k,removed=j,patch=h,bits=bits))
    for option in options:
        if option['features']['Form']!='drop':continue
        full=next(o for o in options if o['origin']==option['origin'] and o['removed'] is None)
        if full['bits'] and option['bits']:effects.append((full['bits'],option['bits']))
    delta=iter(invoke('effects',effects) if effects else [])
    for option in options:
        if option['features']['Form']=='drop' and option['bits'] and any(o['origin']==option['origin'] and
           o['features']['Form']=='original' and o['bits'] for o in options):option['effect']=next(delta)
    row=dict(repo=repo,repeat=rep,bills=bills,invalid=failures,options=options)
    record(run/(key+'-trial.json'),row,live)
    print(key,repo,len(options),flush=True)
    return row

def choose(program,rows):
    # Never pass private results, edit contents or repository identities to the selector.
    return invoke('choose',dict(program=program,pools=[[o['features'] for o in r['options']] or
        [dict(Form='original',Repro=0,Control=0,Hunks=1,Lines=1,Bytes=0,Order=0)] for r in rows]))

def passed(o):return bool(o['bits']) and all(o['bits'])
def score(rows,choices):
    return [int(bool(r['options']) and i>=0 and passed(r['options'][i])) for r,i in zip(rows,choices,strict=True)]
def first(rows):
    return [0 if not r['invalid'][0] else -1 for r in rows]
def public(rows):
    return [next((i for i,o in enumerate(r['options']) if o['features']['Form']=='original' and
        o['features']['Repro'] and o['features']['Control']),0) if r['options'] else -1 for r in rows]

def teach(g,rows,previous,live):
    # Only earlier development receipts and this completed development block.
    trials=[[dict(**o['features'],passed=passed(o),effect=o.get('effect')) for o in r['options']] for r in rows]
    proposals,bill=request(f'plan-{g}','synthesize',dict(previous=previous,trials=trials),live)
    candidates=[];invalid=0
    for spec in ([previous] if previous else [])+proposals[:3]:
        try:
            item=choose(spec,rows)
        except (subprocess.CalledProcessError,ValueError):
            invalid+=1
            continue
        marks=score(rows,item['choices'])
        candidates.append(dict(program=spec,digest=item['Digest'],choices=item['choices'],marks=marks))
    # Empirical tournament. No handwritten rescue policy. Earlier incumbent wins ties.
    best=max(candidates,key=lambda p:sum(p['marks']),default=None)
    result=dict(generation=g,seen=len(rows),bill=bill,invalid=invalid,candidates=candidates,winner=best)
    record(run/f'g{g}.json',result,live)
    print('generation',g,[sum(c['marks']) for c in candidates],flush=True)
    return result

def evaluate(rows,programs):
    selections=dict(cold=first(rows),public=public(rows))
    for g,p in enumerate(programs,1):
        selections['g'+str(g)]=choose(p,rows)['choices'] if p else first(rows)
    return {k:dict(choices=v,marks=score(rows,v)) for k,v in selections.items()}

def verdict(rounds,bills):
    totals={k:sum(sum(r[k]['marks']) for r in rounds) for k in rounds[0]}
    tests={}
    for k in ('cold','public','g1','g2'):
        diff=[[x-y for x,y in zip(r['g3']['marks'],r[k]['marks'],strict=True)] for r in rounds]
        units=[x+y for a,b in zip(diff[:3],diff[3:],strict=True) for x,y in zip(a,b,strict=True)]
        w=sum(v>0 for v in units);l=sum(v<0 for v in units)
        p=sum(math.comb(w+l,i) for i in range(w,w+l+1))/2**(w+l)
        tests[k]=dict(wins=w,losses=l,ties=len(units)-w-l,p=p,sustained=all(sum(d)>0 for d in diff))
    tokens=sum(b['tokens'] or 0 for b in bills)
    complete=all(b['tokens'] and b['seconds'] for b in bills)
    downstream=[b for b in bills if b['key'].startswith('r') and int(b['key'].split('-')[1])>=12]
    costs={}
    for metric in ['tokens','seconds']:
        cost=lambda items:sum(b[metric] or 0 for b in items)
        costs[metric]=dict(cold=cost([b for b in downstream if b['key'].endswith('-0')]),public=cost(downstream),g3=cost(bills))
    efficient=complete and all(totals['g3']*v[k]>totals[k]*v['g3'] for k in ('cold','public') for v in costs.values())
    eligible=bool(efficient and totals['g3']>totals['g2']>totals['g1'] and
        all(not v['losses'] and v['p']<=.0125 and v['sustained'] for v in tests.values()))
    return dict(totals=totals,tests=tests,costs=costs,knownTokens=tokens,metered=sum(bool(b['tokens']) for b in bills),
                efficient=bool(efficient),eligible=eligible)

def main(action):
    require(action in ('seal','run','audit') and len(cases)==len(set(c[0] for c in cases))==24,'Study shape')
    live=action=='run'
    with ThreadPoolExecutor(4) as executor:
        seal=run/'seal.json'
        if action=='seal':
            require(not seal.exists(),'Already sealed')
            data=dict(frozen=freeze(),fixtures=list(executor.map(fixture,cases)))
            record(seal,data,True)
            print('sealed',sha(seal.read_bytes()))
            return
        data=read(seal)
        def stage(offset,rep=0):
            require(data['frozen']==freeze(),'Code drift')
            return list(executor.map(trial,[(i,rep,live,data['fixtures'][i]) for i in range(offset,offset+4)]))
        programs=[];train=[];plans=[];prior=None
        for g in (1,2,3):
            train.extend(stage((g-1)*4))
            plan=teach(g,train,prior,live)
            plans.append(plan)
            prior=plan['winner']['program'] if plan['winner'] else None
            programs.append(prior)
        held=[];rounds=[]
        for rep in (0,1):
            for offset in (12,16,20):
                rows=stage(offset,rep)
                result=evaluate(rows,programs)
                held.extend(rows);rounds.append(result)
                print('held',offset,rep,{k:sum(v['marks']) for k,v in result.items()},flush=True)
        bills=[b for row in train+held for b in row['bills']]+[p['bill'] for p in plans]
        require(len(bills)==len({b['dispatch'] for b in bills})==75 and data['frozen']==freeze(),'Final drift')
        report=dict(model='glm-5.3-flash',seal=sha(seal.read_bytes()),plans=plans,rounds=rounds,
            verdict=verdict(rounds,bills),trials=train+held)
        record(run/'report.json',report,live)
        print(report['verdict'])

if __name__=='__main__':
    import sys
    os.umask(0o077)
    run.mkdir(parents=True,exist_ok=True)
    with (run/'lock').open('a') as lock:
        fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
        main(sys.argv[1])
