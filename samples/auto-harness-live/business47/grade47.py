"""Only execute historical fixes after replaying and locking every live decision."""
from common47 import *
import evolve47 as e
import math,concurrent.futures

def bits(actual,truth):
    if not actual or not truth or len(actual)!=len(truth):return None
    return ''.join('1' if encode(a)==encode(b) else '0' for a,b in zip(actual,truth))

def fixture(i,t,b):
    check(t['repo']==b['repo'] and git(t,'rev-parse',b['commit']+'^').strip()==t['base'],'parent')
    xs=t['public']+b['inputs']
    check(len(xs)==len(set(map(encode,xs))) and len(xs)>=6,'coverage')
    old=probe(source(t,t['base']),xs)
    try:fixed=probe(source(t,b['commit']),xs)
    except ValueError:fixed=None
    pattern=bits(old,fixed)
    valid=bool(pattern and pattern.startswith('01') and '0' in pattern[2:] and '1' in pattern[2:]
               and encode(fixed[:2])==encode(t['expected']))
    row=dict(repo=t['repo'],base=t['base'],fix=b['commit'],valid=valid,old=pattern,reference=digest(fixed))
    return row,xs,fixed

def total(bills):
    return dict(calls=len(bills),tokens=sum(b['tokens'] or 0 for b in bills),
                seconds=math.fsum(b['seconds'] or 0 for b in bills),
                complete=all(b['tokens'] and b['seconds'] for b in bills),
                truncated=sum(b['stop']=='max_tokens' for b in bills),
                errors=sum(bool(b['error']) for b in bills))

def assess(data):
    train=data['train'];held=data['held'];lessons=data['lessons']
    bills=[b for r in train+held for b in r['bills']]+[l['bill'] for l in lessons]
    check(len({b['dispatch'] for b in bills})==len({b['key'] for b in bills})==len(bills),'duplicate')
    stats=[]
    for g in range(4):
        rows=[r for r in held if r['generation']==g]
        attempts=[b for r in rows for b in r['bills']]
        development=[b for r in train[:2*g] for b in r['bills']]+[l['bill'] for l in lessons[:g]]
        stats.append(dict(correct=sum(r['passed'] for r in rows),accepted=sum(r['accepted'] for r in rows),
            rounds=[sum(r['passed'] for r in rows if r['repeat']==j) for j in range(2)],
            test=total(attempts),full=total(attempts+development)))
    delta=[sum(r['passed']*((r['generation']==3)-(r['generation']==0)) for r in held if r['index']==i)
           for i in sorted(set(r['index'] for r in held))]
    wins=sum(v>0 for v in delta);losses=sum(v<0 for v in delta)
    p=sum(math.comb(wins+losses,k) for k in range(wins,wins+losses+1))/2**(wins+losses)
    a,z=stats[0],stats[3]
    eligible=all(f['valid'] for f in data['fixtures']) and total(bills)['complete'] and not losses and p<=.05 and all(
        s['correct']<t['correct'] for s,t in zip(stats,stats[1:])) and all(
        i<j for i,j in zip(a['rounds'],z['rounds'])) and all(
        a['full'][k]*z['correct']>z['full'][k]*a['correct'] for k in ('tokens','seconds'))
    return dict(actual=total(bills),arms=stats,wins=wins,losses=losses,p=p,eligible=eligible)

def grade(write):
    data,patches=e.main('audit')
    lock=digest(data)
    check(len(list(study.glob('*.start')))==sum(len(r['bills']) for r in data['train']+data['held'])+3,'intent count')
    tasks=read(home/'tasks.json')
    with concurrent.futures.ThreadPoolExecutor(4) as pool:
        refs=list(pool.map(lambda x:fixture(*x),((i,t,b) for i,(t,b) in enumerate(zip(tasks,read(home/'hidden.json'),strict=True)))))
    data.update(selection=lock,seal=digest(read(study/'seal.json')),fixtures=[r[0] for r in refs])
    cache={}
    for row in data['train']+data['held']:
        i=row['index'];key=(i,row['patch'])
        meta,xs,truth=refs[i]
        if key not in cache:
            code=patches.get(key)
            cache[key]=bits(probe(code,xs),truth) if code else None
        row.update(bitmap=cache[key],passed=bool(meta['valid'] and cache[key]=='1'*len(xs)))
    data['summary']=assess(data)
    pin(study/'grade.json',data,write)
    path=report/'report.json'
    if write:
        report.mkdir(exist_ok=True,parents=True)
        if not path.exists():path.write_text(json.dumps(data,indent=2)+'\n')
    check(encode(data)==encode(read(path)),'public report')
    print(data['summary'])
    for i,(meta,_,_) in enumerate(refs):print(i,meta['repo'],meta['valid'],meta['old'])
if __name__=='__main__':
    check(sys.argv[1:] in (['record'],['audit']),'mode')
    grade(sys.argv[1]=='record')
