"""Check public summaries; --local additionally verifies private receipts and replays the two hosts."""
import sys,zipfile,subprocess,math
from pathlib import Path
base=Path(__file__).resolve().parent
sys.path.insert(0,str(base/'counterexample'))
import study as s
from fixtures44 import read,check,sha,encode,root,here
docs=base.parents[1]/'docs/auto-harness-history/study-44'
archive=root/'receipts.zip'

def verify(summary):
    main=summary['study']
    held=sum(main['rounds'],[])
    train=main['train']
    check([len(r) for r in main['rounds']]==[3]*6 and len(train)==6,'waves')
    check(len(set(t['repo'] for t in s.tasks))==15,'repositories')
    bills=list(main['learning'])
    check(len(bills)==len(main['policies'])==3,'policies')
    for r,(i,rep) in zip(train+held,[(i,0) for i in range(15)]+[(i,1) for i in range(6,15)],strict=True):
        check((i,rep,s.tasks[i]['repo'])==(r['index'],r['rep'],r['repo']),'assignment')
        arms=['initial','blind','evidence']+['g'+str(n+1) for n in range(min(3,i//2))]
        first=r['attempts']['initial']
        skip=first['public'] and not first['failures']
        active=arms[:1] if skip else arms
        check(set(active)==set(r['attempts'])==set(r['bills']),'dispatch arms')
        check(r['choices']=={arm:'initial' if skip else arm for arm in arms},'selection')
        for k,a in r['attempts'].items():
            check(a['public']==(bool(a['patch']) and not {'0','1'}.intersection(a['failures'])),'public mismatch')
            for d in (a['failures'],a['hidden'] or {}):
                check(set(d.values())<={'unfixed','divergent','regression'},'failure class')
            check(r['bills'][k]['key']==f'{rep}-{i:02}-{k}','bill')
        def passed(a):return a['public'] and not a['failures'] and a['hidden']=={}
        check(r['marks']=={k:passed(r['attempts'][v]) for k,v in r['choices'].items()},'marks')
        r['bills']={k:r['bills'][k] for k in active}
        bills.extend(r['bills'].values())
    check(s.gate(train,main['rounds'],main['learning'])==main['verdict'],'gate')
    rows=summary['sdk']['rows']
    check(len(rows)==18 and {(r['index'],r['arm']) for r in rows}==
          {(i,k) for i in range(6,15) for k in ('plain','learned')},'sdk assignment')
    for r in rows:
        attempts=r['Attempts']
        check(len(r['bills'])+1==len(attempts)<=3 and r['repo']==s.tasks[r['index']]['repo'],'budget')
        check([a['PatchHash'].lower() for a in attempts if a['PatchHash']]==r['patches'],'patches')
        check((attempts[-1]['Rejection'] is None)==r['passed'],'terminal decision')
        for j,a in enumerate(attempts):
            count=sum(a[k] for k in ('Regressions','Unfixed','Divergent'))
            if a['Rejection'] in (None,'holdout rejected'):check(j==len(attempts)-1,'private retry')
            if a['Rejection'] is None:check(count==0 and a['PatchHash'],'missing evidence')
            elif a['Rejection']=='invalid or repeated operator':check(not a['PatchHash'],'invalid program')
            else:check(count>0 and a['Rejection'] in ('counterexample','holdout rejected'),'mismatch')
        bills.extend(r['bills'])
    check(len(bills)==len({b['dispatch'] for b in bills}),'duplicate dispatch')
    print('primary',s.totals(held),'eligible',main['verdict']['eligible'])
    print('sdk',{a:sum(r['passed'] for r in rows if r['arm']==a) for a in ('plain','learned')})
    print('dispatches',len(bills),'metered',sum(bool(b['tokens']) for b in bills),'known tokens',sum(b['tokens'] or 0 for b in bills))
    return bills

def paths():
    for d in ('study','sdk','cli','sdk-cli'):
        for p in sorted((root/d).iterdir()):
            if p.suffix in (('.json','.dll') if d.endswith('cli') else ('.json','.start')):
                yield p,d+'/'+p.name
    for p in [*sorted(here.glob('*.py')),here/'tasks.json',here/'runner.cjs',base/'counterexample_sdk.py',base/'autopatch/run.py']:
        yield p,str(p.relative_to(base))

def local(summary,bills):
    meta=read(docs/'receipts.json')
    check(sha(archive.read_bytes())==meta['sha256'],'archive')
    with zipfile.ZipFile(archive) as z:
        files=list(paths())
        check(len(files)==meta['count']==len(z.namelist()),'count')
        for p,name in files:check(p.read_bytes()==z.read(name),name)
    starts=[]
    for group in ('study','sdk'):
        check(sha((root/group/'seal.json').read_bytes())==summary[group]['seal'],'seal')
        check(read(root/group/'report.json')==summary[group],'summary')
        starts.extend(read(p)['dispatch'] for p in (root/group).glob('*.start'))
    check(sorted(starts)==sorted(b['dispatch'] for b in bills),'dispatch set')
    for p in (here/'study.py',base/'counterexample_sdk.py'):
        subprocess.run([sys.executable,'-B',p,'audit'],check=True,stdout=subprocess.DEVNULL)
    print('verified archive and replay')

def save(summary):
    docs.mkdir(exist_ok=True)
    with zipfile.ZipFile(archive,'x',zipfile.ZIP_DEFLATED) as z:
        for p,name in paths():z.write(p,name)
        count=len(z.namelist())
    archive.chmod(0o600)
    for name,x in [('report',summary),('receipts',dict(count=count,sha256=sha(archive.read_bytes())))]:
        (docs/(name+'.json')).write_text(s.json.dumps(x,indent=2,sort_keys=True)+'\n')

if __name__=='__main__':
    check(sys.argv[1:] in ([],['--local'],['--archive']),'arguments')
    pack=sys.argv[1:]==['--archive']
    data={g:read(root/g/'report.json') for g in ('study','sdk')} if pack else read(docs/'report.json')
    bills=verify(data)
    if pack:save(data)
    if sys.argv[1:]:local(data,bills)
