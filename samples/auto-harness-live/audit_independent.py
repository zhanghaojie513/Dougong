"""Public consistency checks and private replay for the parent-only experiment."""
from pathlib import Path
import sys,json,zipfile,os,subprocess
sys.path.insert(0,str(Path(__file__).resolve().parent/'independent'))
import grade as g
from contract import check,read,sha,base,work,run,tasks,script,host
archive=work/'receipts.zip'

def audit(data):
    refs=data['refs']
    check(len(tasks)==len(refs)==len(set(t['repo'] for t in tasks))==18,'tasks')
    check(len(data['policies'])==len(data['learning'])==3,'generation count')
    bills=list(data['learning'])
    train=[bills[:j] for j in (1,2,3)]
    held=[]
    for i,(t,ref,claims) in enumerate(zip(tasks,refs,data['claims'],strict=True)):
        check(ref['repo']==t['repo'] and ref['index']==i,'identity')
        check(0<len(ref['changed'])<ref['tests'] and len(ref['wrong'])<=ref['agreements']<=6,'labels')
        check([b['key'] for b in claims]==[f'{i:02}-doc',f'{i:02}-test'],'context views')
        bills+=claims
        if i>=6:held+=claims
        else:
            for k in range(i//2,3):train[k]+=claims
    expected=[(i,0) for i in range(18)]+[(i,1) for i in range(6,18)]
    for row,(i,rep) in zip(data['rows'],expected,strict=True):
        check((row['index'],row['rep'])==(i,rep),'assignment')
        attempts=row['attempts']
        arms=['direct']
        if refs[i]['usable']:arms+=['plain']+['g'+str(j+1) for j in range(i//2 if i<6 else 0,3)]
        check(set(attempts)==set(arms),'intervention')
        winner=None;previous=[];marks={};passed={}
        for a in arms:
            v=attempts[a]
            b=v['bill']
            check(b['key']==f'{rep}-{i:02}-{a}','dispatch identity')
            bills.append(b)
            if i>=6:held.append(b)
            else:
                for k in range(max(i//2,int(a[-1])-1 if a.startswith('g') else 0),3):train[k].append(b)
            bits=v['bits']
            check(not bits or (v['patch'] and len(bits)==refs[i]['tests'] and all(type(x)==bool for x in bits)),'checks')
            check(v['passed']==(bool(bits) and all(bits)),'score')
            check(not v['accepted'] or v['patch'] and refs[i]['usable'],'missing candidate')
            if v['patch']:
                check(passed.setdefault(v['patch'],v['passed'])==v['passed'],'unstable patch')
            winner=g.select(winner,v)
            previous.append(winner)
        if i>=6:
            previous+=[winner]*(5-len(previous))
            d=attempts['direct']
            marks['direct']=d['passed']
            for n,a in enumerate(g.arms):
                if n:
                    candidate=d if d['accepted'] else attempts.get(a,{})
                    marks[a]=bool(candidate.get('accepted') and candidate['passed'])
                    marks['raw_'+a]=bool(attempts.get(a,{}).get('passed'))
                marks['archive_'+a]=passed.get(previous[n],False)
        check(row['snapshots']==previous,'retention')
        check(marks==row['marks'],'decision')
    check(len(bills)==len(set(b['dispatch'] for b in bills))==data['dispatches'],'duplicate')
    check(sum(b['tokens'] or 0 for b in bills)==data['tokens'] and
          sum(bool(b['tokens']) for b in bills)==data['metered'],'usage')
    check(g.summarize(data['rows'][6:],held,train)==data['verdict'],'gate')
    print('dispatches',len(bills),'metered',data['metered'],'tokens',data['tokens'])
    print(data['verdict']['total'],'eligible',data['verdict']['eligible'])
    return bills

def paths():
    for folder in (run,work/'cli'):
        for p in sorted(folder.iterdir()):
            if p.suffix in (('.json','.start') if folder==run else ('.json','.dll')):
                yield p,str(p.relative_to(work))
    for p in [*sorted(base.glob('*.py')),*sorted(base.glob('*.json')),script,
              script.with_name('fixtures44.py'),Path(host.__file__)]:
        yield p,str(p.relative_to(base.parent))

def pack():
    os.umask(0o077)
    with zipfile.ZipFile(archive,'x',zipfile.ZIP_DEFLATED) as z:
        for p,name in paths():z.write(p,name)
        count=len(z.namelist())
    with (g.docs/'receipts.json').open('x') as f:
        json.dump(dict(count=count,sha256=sha(archive.read_bytes()),report=sha((g.docs/'report.json').read_bytes())),f,indent=2)

def local(bills):
    info=read(g.docs/'receipts.json')
    check(sha(archive.read_bytes())==info['sha256'] and sha((g.docs/'report.json').read_bytes())==info['report'],'archive')
    with zipfile.ZipFile(archive) as z:
        files=list(paths())
        check(len(z.namelist())==len(files)==info['count'],'count')
        for p,name in files:check(z.read(name)==p.read_bytes(),name)
    check(sorted(read(p)['dispatch'] for p in run.glob('*.start'))==sorted(b['dispatch'] for b in bills),'intents')
    for p in ('contract.py','evolve45.py','grade.py'):
        subprocess.run([sys.executable,'-B',base/p,'audit'],check=True,stdout=subprocess.DEVNULL)
    print('parent, decisions, receipts and blind scoring replayed')
if __name__=='__main__':
    check(sys.argv[1:] in ([],['--local'],['--archive']),'arguments')
    bills=audit(read(g.docs/'report.json'))
    if sys.argv[1:]==['--archive']:pack()
    if sys.argv[1:]:local(bills)
