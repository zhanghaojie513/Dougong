"""Prospective paired intervention on history, with immutable dispatch and per-task selection receipts."""
from fixtures44 import *
import concurrent.futures,fcntl,difflib,math
sys.path.insert(0,str(here.parent/'autopatch'))
import run as provider
provider.cli=root/'cli/auto-harness-live.dll'
directory=provider.run=root/'study'
pin=provider.pin
tasks=read(here/'tasks.json')

def frozen():
    paths=[here/'tasks.json',script,*here.glob('*.py'),Path(provider.__file__),node,Path(sys.executable).resolve(),
           *provider.cli.parent.glob('*.dll'),*provider.cli.parent.glob('*.json')]
    return {p.name:sha(p.read_bytes()) for p in paths}

def compare(ref,outputs,indices):
    result={}
    for j,v in zip(indices,outputs,strict=True):
        old,new=ref['old'][j],ref['new'][j]
        if encode(v)==encode(new):continue
        if encode(old)==encode(new):kind='regression'
        elif encode(v)==encode(old):kind='unfixed'
        else:kind='divergent'
        result[j]=kind
    return result

def evidence(ref,outputs,failures):
    # One short witness per observed failure class. Do not send the full search corpus.
    by={}
    for j,kind in failures.items():
        x=ref['inputs'][j]
        if kind not in by or len(encode(x))<len(encode(ref['inputs'][by[kind]])):by[kind]=j
    return [dict(kind=k,input=ref['inputs'][j],original=ref['old'][j],actual=outputs[j],
                 expected=ref['new'][j]) for k,j in sorted(by.items())]

def trial(i,rep,policies,live,refs):
    key=f'{rep}-{i:02}'
    task=tasks[i]
    ref=fixture(task)
    check(ref==refs[i],'fixture drift '+key)
    original=sources(task)[0]
    cut=ref['cut']
    public=[dict(input=x,original=ref['old'][j],expected=ref['new'][j]) for j,x in enumerate(task['public'])]
    programs={};bills={};patches={};attempts={};feedback={}
    def propose(arm,prior=None,lesson=None,blind=False):
        payload=dict(source=original,call=task['call'],public=public)
        if prior:
            payload.update(previous=programs[prior],feedback=feedback[prior]['public' if blind else 'full'])
        if lesson:payload.update(lessons=lesson)
        program,bills[arm]=provider.request(key+'-'+arm,'rewrite-js',payload,live)
        programs[arm]=program
        changed=sandbox(program=program,context=dict(source=original)) if 0<len(program)<=9000 else None
        reason='invalid transform'
        if changed==original:reason='unchanged'
        elif changed:
            diff=''.join(difflib.unified_diff(original.splitlines(True),changed.splitlines(True)))
            h=sha(changed.encode())
            pin(directory/(key+'-'+arm+'-patch.json'),dict(patch=h,diff=diff),live)
            out=sandbox(source=changed,call=task['call'],inputs=ref['inputs'][:cut])
            if out:
                patches[h]=changed
                failures=compare(ref,out,range(cut))
                visible={j:v for j,v in failures.items() if j<2}
                feedback[arm]=dict(public=evidence(ref,out,visible) or 'public passed',full=evidence(ref,out,failures))
                attempts[arm]=dict(patch=h,public=not visible,failures=failures)
                return
            reason='patched module failed to run'
        attempts[arm]=dict(patch=None,public=False,failures={})
        feedback[arm]=dict(public=reason,full=reason)
    def clean(arm):return attempts[arm]['public'] and not attempts[arm]['failures']
    propose('initial')
    choices={'initial':'initial'}
    for arm,policy in [('blind',None),('evidence',None)]+[(f'g{n}',p) for n,p in enumerate(policies,1)]:
        if clean('initial'):
            choices[arm]='initial'
            continue
        propose(arm,'initial',policy,arm=='blind')
        # One revision per arm. A failed revision is never promoted as a repair.
        choices[arm]=arm
    pin(directory/(key+'-selection.json'),dict(attempts=attempts,choices=choices,feedback=feedback),live)
    # No private output participates in revision, selection or policy induction.
    for rec in attempts.values():
        h=rec['patch']
        out=sandbox(source=patches[h],call=task['call'],inputs=ref['inputs'][cut:]) if h else None
        rec['hidden']=compare(ref,out,range(cut,len(ref['inputs']))) if out else None
    marks={k:clean(a) and attempts[a]['hidden']=={} for k,a in choices.items()}
    row=dict(index=i,rep=rep,repo=task['repo'],attempts=attempts,bills=bills,choices=choices,marks=marks)
    pin(directory/(key+'-result.json'),row,live)
    print(key,task['repo'],marks,flush=True)
    training=[dict(transform=programs[k][:1800],observed=feedback[k]['full']) for k in attempts]
    return row,training

def totals(rows):
    return {a:sum(r['marks'][a] for r in rows) for a in rows[0]['marks']}
def gate(train,rounds,learning):
    held=sum(rounds,[])
    bills=[b for r in train+held for b in r['bills'].values()]+learning
    check(len(bills)==len({b['dispatch'] for b in bills}),'duplicate dispatch')
    counts=totals(held)
    tests={}
    for arm in ('initial','blind','evidence','g1','g2'):
        units={}
        for r in held:
            units[r['repo']]=units.get(r['repo'],0)+int(r['marks']['g3'])-int(r['marks'][arm])
        w=sum(x>0 for x in units.values());l=sum(x<0 for x in units.values())
        tests[arm]=dict(wins=w,losses=l,ties=len(units)-w-l,
            p=sum(math.comb(w+l,k) for k in range(w,w+l+1))/2**(w+l),
            sustained=all(totals(g)['g3']>totals(g)[arm] for g in rounds))
    complete=all(b['tokens'] and b['seconds'] for b in bills)
    costs={}
    for metric in ('tokens','seconds'):
        costs[metric]={}
        for a in counts:
            cost=[b for r in held for k,b in r['bills'].items() if k in ('initial',a)]
            if a.startswith('g'):
                n=int(a[1:])
                cost+=learning[:n]+[b for r in train[:2*n] for b in r['bills'].values()]
            costs[metric][a]=sum(b[metric] or 0 for b in cost)
    efficient=complete and all(counts['g3']*c[a]>counts[a]*c['g3'] for c in costs.values() for a in ('initial','blind','evidence'))
    eligible=efficient and counts['g3']>counts['g2']>counts['g1'] and all(
        r['p']<=.01 and not r['losses'] and r['sustained'] for r in tests.values())
    return dict(total=counts,tests=tests,costs=costs,eligible=eligible,dispatches=len(bills),
        metered=sum(bool(b['tokens']) for b in bills),tokens=sum(b['tokens'] or 0 for b in bills))

def main(action):
    check(action in ('seal','run','audit'),'action')
    check(len(tasks)==len(set(t['repo'] for t in tasks))==15,'repositories')
    seal=directory/'seal.json'
    if action=='seal':
        check(not seal.exists(),'already frozen')
        refs=list(map(fixture,tasks))
        pin(seal,dict(files=frozen(),refs=refs),True)
        return
    live=action=='run'
    spec=read(seal)
    policies=[];learning=[];train=[];rounds=[]
    with concurrent.futures.ThreadPoolExecutor(4) as pool:
        def stage(start,n,rep=0):
            check(frozen()==spec['files'],'seal drift')
            return list(pool.map(lambda i:trial(i,rep,policies,live,spec['refs']),range(start,start+n)))
        for start in (0,2,4):
            group=stage(start,2)
            train.extend(r for r,_ in group)
            payload=dict(previous=policies[-1] if policies else '',trials=[tr for _,tr in group])
            policy,bill=provider.request('learn-'+str(start),'learn-js',payload,live)
            learning.append(bill)
            policies.append(policy[:900] or payload['previous'])
            pin(directory/f'policy-{start}.json',policies[-1],live)
        for rep in range(2):
            for start in (6,9,12):
                group=stage(start,3,rep)
                rounds.append([r for r,_ in group])
    check(spec['files']==frozen(),'final drift')
    report=dict(model='glm-5.3-flash',seal=sha(seal.read_bytes()),train=train,rounds=rounds,learning=learning,
        policies=[sha(p.encode()) for p in policies],verdict=gate(train,rounds,learning))
    pin(directory/'report.json',report,live)
    print(report['verdict'])

if __name__=='__main__':
    os.umask(0o077)
    directory.mkdir(exist_ok=True)
    with (directory/'lock').open('a') as lock:
        fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
        main(sys.argv[1])
