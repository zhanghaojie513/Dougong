"""Blind scoring only after all decisions. No model requests or writing into the repair archive."""
from evolve45 import *
docs=base.parents[2]/'docs/auto-harness-history/study-45'
arms=('direct','plain','g1','g2','g3')
def summarize(rows,bills,training):
    groups=[rows[:12],rows[12:]]
    def count(g):return {k:sum(r['marks'][k] for r in g) for k in g[0]['marks']}
    costs={}
    for arm in arms:
        selected=[b for b in bills if b['key'].endswith('-direct')]
        if arm!='direct':
            selected.extend(b for b in bills if b['mode'].startswith('contract-') or b['key'].endswith('-'+arm))
        if arm.startswith('g'):selected+=training[int(arm[1:])-1]
        costs[arm]=dict(tokens=sum(b['tokens'] or 0 for b in selected),
            seconds=math.fsum(b['seconds'] or 0 for b in selected),complete=all(b['tokens'] and b['seconds'] for b in selected))
    totals=count(rows)
    rounds=list(map(count,groups))
    tests={}
    for arm in arms[:-1]:
        deltas=[sum(int(g[j]['marks']['g3'])-int(g[j]['marks'][arm]) for g in groups) for j in range(12)]
        w=sum(d>0 for d in deltas);l=sum(d<0 for d in deltas)
        tests[arm]=dict(wins=w,losses=l,ties=12-w-l,p=sum(math.comb(w+l,j) for j in range(w,w+l+1))/2**(w+l))
    eligible=(all(c['complete'] for c in costs.values()) and totals['g3']>totals['g2']>totals['g1']
        and all(t['losses']==0 and t['p']<=.0125 for t in tests.values())
        and all(g['g3']>g[a] for a in arms[:-1] for g in rounds)
        and all(totals['g3']*costs[k][m]>totals[k]*costs['g3'][m] for k in ('direct','plain') for m in ('tokens','seconds')))
    return dict(total=totals,rounds=rounds,costs=costs,tests=tests,eligible=eligible)

def grade():
    decisions=read(run/'decisions.json')
    spec=read(run/'design.json')
    check(sha(encode(spec))==decisions['design'] and spec['files']==freeze_repair(),'decision drift')
    check([(r['index'],r['rep']) for r in decisions['rows']]==[(i,0) for i in range(18)]+[(i,1) for i in range(6,18)],'incomplete')
    blind=read(base/'blind.json')
    records=read(run/'parents.json')['records']
    contracts=read(run/'contracts.json')
    allb=list(decisions['learning']);held=[];train=[];training=[list(decisions['learning'][:k]) for k in (1,2,3)]
    for i,c in enumerate(contracts):
        allb+=c['bills']
        if i>=6:held+=c['bills']
        else:
            for j in range(i//2,3):training[j]+=c['bills']
    results=[];refs=[];cache={}
    for i,(t,b) in enumerate(zip(tasks,blind,strict=True)):
        check(t['repo']==b['repo'],'pair')
        path=work/'repos'/t['repo'].replace('/','--')
        def git(*args):return subprocess.check_output(['git','-C',path,*args]).decode()
        check(git('rev-parse',b['fix']+'^').strip()==t['base'],'commit')
        fixed=git('show',b['fix']+':'+t['path'])
        xs=t['inputs']+b['inputs']
        check(len(set(map(encode,xs)))==len(xs),'overlap')
        old=observe(records[i]['source'],t,xs)
        truth=observe(fixed,t,xs)
        check(old and truth and truth==observe(fixed,t,xs) and old[:6]==records[i]['old'],'unstable')
        changed=[j for j,(x,y) in enumerate(zip(old,truth,strict=True)) if encode(x)!=encode(y)]
        claim=spec['claims'][i]
        wrong=[j for j,x in claim['expected'].items() if encode(x)!=encode(truth[int(j)])]
        refs.append(dict(index=i,repo=t['repo'],changed=changed,tests=len(xs),usable=claim['usable'],
            agreements=len(claim['expected']),wrong=wrong,reference=sha(encode(truth))))
        cache[i]=(xs,truth)
    for row in decisions['rows']:
        i=row['index'];t=tasks[i];xs,truth=cache[i];rec=records[i]
        verdicts={};patches={};byarm={}
        for a,v in row['attempts'].items():
            bill=v['bill'];allb.append(bill)
            if i>=6:held.append(bill)
            else:
                for k in range(max(i//2,int(a[-1])-1 if a.startswith('g') else 0),3):
                    training[k].append(bill)
            patch=apply(rec['source'],v['edits'])
            out=observe(patch,t,xs) if patch else None
            check(not patch or sha(patch.encode())==v['patch'],'hash')
            check(not out or out[:6]==v['out'],'changed execution')
            bits=[encode(x)==encode(y) for x,y in zip(out,truth,strict=True)] if out else []
            passed=bool(bits) and all(bits)
            if v['patch']:patches[v['patch']]=passed
            byarm[a]=dict(patch=v['patch'],accepted=v['accepted'],bits=bits,passed=passed,bill=bill)
        if i>=6:
            verdicts['direct']=byarm['direct']['passed']
            for n,arm in enumerate(arms):
                if n:
                    candidate=byarm.get(arm,{})
                    verdicts[arm]=bool(byarm['direct']['accepted'] and byarm['direct']['passed'] or
                        not byarm['direct']['accepted'] and candidate.get('accepted') and candidate['passed'])
                    verdicts['raw_'+arm]=bool(candidate.get('passed'))
                verdicts['archive_'+arm]=patches.get(row['snapshots'][n],False)
        results.append(dict(index=i,rep=row['rep'],attempts=byarm,snapshots=row['snapshots'],marks=verdicts))
    check(len(allb)==len(set(b['dispatch'] for b in allb))==len(list(run.glob('*.start'))),'dispatches')
    return dict(model='glm-5.3-flash',design=decisions['design'],decisions=sha(encode(decisions)),
        learning=decisions['learning'],policies=decisions['policies'],claims=[c['bills'] for c in contracts],
        refs=refs,rows=results,verdict=summarize(results[6:],held,training),
        dispatches=len(allb),metered=sum(bool(b['tokens']) for b in allb),tokens=sum(b['tokens'] or 0 for b in allb))
if __name__=='__main__':
    data=grade()
    if sys.argv[1:]==['--record']:
        docs.mkdir(exist_ok=True)
        with (docs/'report.json').open('x') as f:json.dump(data,f,indent=2)
    check(data==read(docs/'report.json'),'report')
    print(data['verdict'])
