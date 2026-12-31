"""Offline consistency checks and local-only evidence packaging. No provider requests."""
import sys, zipfile
from pathlib import Path
base=Path(__file__).resolve().parent
sys.path.insert(0,str(base/'autopatch'))
import run as h
docs=base.parents[1]/'docs/auto-harness-history/study-43'
archive=h.root/'receipts.zip'
groups=('study','abstract','confirmation')
check=h.require

def validate(row,task,banks):
    c=row['candidates']
    for v in c.values():
        bits=v['bits']
        check(len(bits)==len(task[7]) and all(type(b)==bool for b in bits),'bits')
        check(v['visible']==all(bits[:2]),'private selection')
    attempts=row['attempts']
    check(set(c)=={a['patch'] for a in attempts},'missing attempts')
    def first(origin):
        return next((a['patch'] for a in attempts if a['origin']==origin and
                     (origin=='direct' or c[a['patch']]['visible'])),None)
    d=first('direct')
    f=first('fresh')
    choices=dict(direct=d,fresh=f,retry=d if d and c[d]['visible'] else f)
    bank=origin=None
    allowed={'direct','fresh'}
    for k,ids in enumerate(banks,1):
        for i in ids:
            allowed.add(str(i))
            if bank is None:
                bank=first(str(i))
                if bank:origin=i
        choices['bank'+str(k)]=bank
        choices['g'+str(k)]=bank or choices['retry']
    check(all(a['origin'] in allowed for a in attempts) and origin==row['origin'],'bank')
    check(choices==row['choices'],'selection')
    check({a:bool(x and all(c[x]['bits'])) for a,x in choices.items()}==row['marks'],'marks')

def verify(data):
    primary,extra,confirm=[data[g] for g in groups]
    tasks=h.tasks+h.read(base/'confirmation.json')
    check(len(tasks)==len(set(t[0] for t in tasks))==45,'repositories')
    train=primary['train']
    rounds=primary['rounds']
    banks=[[r['index'] for r in train[i:i+5] if r['marks']['fresh']] for i in (0,5,10)]
    check(banks==primary['banks'] and len(train)==15,'training')
    check([len(g) for g in rounds]==[5,5,5,3]*2,'rounds')
    check(h.gate(train,rounds)==primary['verdict'],'gate')
    accepted=[]
    bills=[]
    for n,w in zip((5,10,15),extra['waves'],strict=True):
        bills.append(w['bill'])
        dev=w['dev']
        check([v['index'] for v in dev]==list(range(n)),'future data')
        ok=sum(v['passed'] for v in dev)>=2 and not any(v['patch'] and not v['passed'] for v in dev)
        check(ok==w['accepted'],'admission')
        accepted.append([n-1] if ok else [])
    check(set(extra['held'])=={str(b[0]+1) for b in accepted if b},'held operators')
    for group in extra['held'].values():
        check([v['index'] for v in group]==list(range(15,33)),'held shape')
    rows=train+sum(rounds,[])+confirm['rows']
    indices=[(i,0) for i in range(33)]+[(i,1) for i in range(15,33)]+[(i,0) for i in range(33,45)]
    for row,(i,rep) in zip(rows,indices,strict=True):
        check((row['index'],row['rep'],row['repo'],row['kind'])==(i,rep,tasks[i][0],tasks[i][4]),'task')
        validate(row,tasks[i],accepted if i>=33 else banks[:i//5])
        for bill,mode in zip(row['bills'],('direct','operator'),strict=True):
            check(bill['key']==f't{rep}-{i:02}-{mode}' and bill['mode']==mode,'bill')
            bills.append(bill)
    check(len(set(b['dispatch'] for b in bills))==len(bills)==129,'duplicate dispatch')
    check(h.total(confirm['rows'])==confirm['total'],'confirmation')
    print('dispatches',len(bills),'metered',sum(bool(b['tokens']) for b in bills),
          'known tokens',sum(b['tokens'] or 0 for b in bills),'eligible',primary['verdict']['eligible'])

def files():
    for g in groups+('cli','abstract-cli'):
        for p in sorted((h.root/g).iterdir()):
            if p.suffix in (('.dll','.json') if g.endswith('cli') else ('.json','.start','.diff')):
                yield p,g+'/'+p.name
    for p in [*sorted(h.here.glob('*.py')),h.script,h.here/'tasks.json',base/'confirmation.json',
              base/'autopatch_generalize.py',base/'confirm_autopatch.py']:
        yield p,str(p.relative_to(base))

def write(data):
    docs.mkdir(exist_ok=True)
    with zipfile.ZipFile(archive,'x',zipfile.ZIP_DEFLATED) as z:
        for p,name in files():z.write(p,name)
        info=dict(count=len(z.namelist()),seals={g:h.sha((h.root/g/'seal.json').read_bytes()) for g in groups})
    archive.chmod(0o600)
    info['sha256']=h.sha(archive.read_bytes())
    for key,val in [('report',data),('receipts',info)]:
        (docs/(key+'.json')).write_text(h.json.dumps(val,indent=2,ensure_ascii=False)+'\n')

def local(data):
    info=h.read(docs/'receipts.json')
    check(h.sha(archive.read_bytes())==info['sha256'],'archive digest')
    with zipfile.ZipFile(archive) as z:
        paths=list(files())
        check(len(z.namelist())==info['count']==len(paths),'count')
        for p,name in paths:check(z.read(name)==p.read_bytes(),name)
    for g in groups:
        check(info['seals'][g]==h.sha((h.root/g/'seal.json').read_bytes()),'seal')
        check(h.read(h.root/g/'report.json')==data[g],'local summary')
    check(info['seals']['study']==data['study']['seal'],'primary seal')
    for script in (h.here/'run.py',base/'autopatch_generalize.py',base/'confirm_autopatch.py'):
        env=h.os.environ.copy()
        env.pop('DOUGONG_AUTOPATCH_DIR',None)
        h.subprocess.run([sys.executable,'-B',script,'audit'],check=True,env=env,stdout=h.subprocess.DEVNULL)
    stress=h.subprocess.check_output([sys.executable,'-B',base/'challenge_autopatch.py'])
    check(stress==(docs/'challenge.jsonl').read_bytes(),'challenge replay')
    print('verified local archive and replay')

if __name__=='__main__':
    h.os.umask(0o077)
    check(sys.argv[1:] in ([],['--local'],['--archive']),'arguments')
    pack=sys.argv[1:]==['--archive']
    data={g:h.read(h.root/g/'report.json') for g in groups} if pack else h.read(docs/'report.json')
    verify(data)
    if pack:write(data)
    if sys.argv[1:]:local(data)
    checks={v['patch']:v for v in map(h.json.loads,(docs/'challenge.jsonl').read_text().splitlines())}
    transfers=[r['choices']['bank3'] for r in data['confirmation']['rows'] if r['marks']['bank3']]
    for patch in transfers:
        v=checks[patch]
        check(v['survives']==(v['valid']>0 and v['errors']==0),'stress decision')
    print('confirmation transfers surviving additional checks',sum(checks[p]['survives'] for p in transfers),
          'of',len(transfers))
