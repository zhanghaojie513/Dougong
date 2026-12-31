"""Verify public paired accounting, or additionally package and compare the local raw receipts."""
import hashlib,json,math,os,sys,zipfile
from pathlib import Path
home=Path(__file__).resolve().parent
folder=home.parents[2]/'artifacts/transfer48'
published=home.parents[2]/'docs/auto-harness-history/study-48'

def check(condition,label):
    if not condition:raise ValueError(label)
def read(p):return json.loads(p.read_bytes())
def digest(p):return hashlib.sha256(p.read_bytes()).hexdigest()

def count(rows):
    return dict(calls=len(rows),tokens=sum(r['tokens'] or 0 for r in rows),
                complete=all(r['tokens'] and r['seconds'] for r in rows),
                seconds=math.fsum(r['seconds'] or 0 for r in rows))

def audit(base,revision):
    train=base['train'];held=base['held']
    check([r['index'] for r in train]==list(range(6)),'development')
    check([(r['index'],r['rep']) for r in held]==[(i,j) for j in range(2) for i in range(6,16)],'pairing')
    def bills(rows):return [a['bill'] for row in rows for a in row['attempts']]
    allb=bills(train+held)
    check(count(allb)==base['actual'],'base charges')
    for row in train+held:
        attempts=row['attempts']
        check(1<=len(attempts)<=2 and all(a['feedback'] is not None for a in attempts[:-1]),'retry')
        for j,a in enumerate(attempts):
            b=a['bill']
            check(b['key']==f"{row['index']:02}-{row['rep']}-{j}" and b['limit']==(8192,16384)[j],'key')
        last=attempts[-1]
        check(row['approved']==(last['patch'] if last['feedback'] is None else None),'approval')
    extra=revision['bills']
    check(len(extra)==len(revision['quarantine'])==len(revision['revisions']),'revision')
    for b,q,v in zip(extra,revision['quarantine'],revision['revisions']):
        i=q['index']
        check(0<=i<6 and i==v['index'] and b['key']==f'revise-{i}' and train[i]['approved']==q['patch'],'quarantine')
    check(len(set(b['dispatch'] for b in allb+extra))==len(allb+extra),'duplicate dispatch')
    check(len(revision['hits'])==len(base['routes'])==3 and len(revision['chosen'])==len(held),'cohorts')
    for g in range(4):
        routes=base['routes'][g-1] if g else {}
        initial=train[:2*g]+[r for r in held if str(r['index']) not in routes]
        scores=[0,0];approved=0
        for row in held:
            h=routes.get(str(row['index']),row['approved'])
            if h:approved+=1;scores[row['rep']]+=row['scores'][h]
        check(base['arms'][g]==dict(rounds=scores,approved=approved,full=count(bills(initial))),'initial')
        hits=revision['hits'][g-1] if g else []
        check(set(hits)<=set(range(6,16)) and len(hits)==len(set(hits)),'routes')
        rounds=[0,0]
        for row,r in zip(held,revision['chosen']):
            check((row['index'],row['rep'])==(r['index'],r['rep']),'identity')
            check(r['choices'][0] in (None,row['approved']),'baseline')
            if r['index'] not in hits:
                check(r['choices'][g]==r['choices'][0] and r['passed'][g]==r['passed'][0],'fallback')
            check(not r['passed'][g] or r['choices'][g],'missing patch')
            rounds[r['rep']]+=r['passed'][g]
        charges=bills(train[:2*g]+[r for r in held if r['index'] not in hits])
        charges.extend(b for b,q in zip(extra,revision['quarantine']) if q['index']<2*g)
        check(dict(rounds=rounds,costs=count(charges))==revision['arms'][g],'revision cost')
    return allb+extra

def archive(bills,write):
    paths=['initial.py','initial-seal.json','prior.txt','seal.json','routes.json','selection.json','result.json',
           'revision/choices.json','revision/seal.json','binary/auto-harness-live.dll','binary/Dougong.Evolution.dll']
    for b in bills:
        key=('revision/' if b['key'].startswith('revise-') else '')+b['key']
        paths.extend([key+'.start',key+'.json'])
        check(read(folder/(key+'.start'))['dispatch']==b['dispatch'],'receipt')
    files={n:folder/n for n in paths}
    check({p.relative_to(folder).as_posix() for p in folder.rglob('*.start')}=={p for p in paths if p.endswith('.start')},'intent set')
    for p in sorted(home.glob('*.py')):files['source/'+p.name]=p
    path=folder/'receipts.zip'
    if write and not path.exists():
        with zipfile.ZipFile(path,'x',compression=zipfile.ZIP_DEFLATED) as z:
            for key,file in files.items():z.write(file,key)
    with zipfile.ZipFile(path) as z:
        check(z.namelist()==list(files) and all(z.read(k)==v.read_bytes() for k,v in files.items()),'archive')
    return dict(count=len(files),sha256=digest(path))

if __name__=='__main__':
    os.umask(0o077)
    check(sys.argv[1:] in (['record'],['local'],['public']),'mode')
    bills=audit(read(published/'report.json'),read(published/'revision.json'))
    summary=dict(actual=count(bills),public={n:digest(published/n) for n in ['report.json','revision.json']})
    path=published/'receipts.json'
    if sys.argv[1]!='public':summary['archive']=archive(bills,sys.argv[1]=='record')
    if sys.argv[1]=='record' and not path.exists():path.write_text(json.dumps(summary,indent=2)+'\n')
    expected=read(path)
    if sys.argv[1]=='public':expected.pop('archive')
    check(summary==expected,'summary')
    print(summary)
