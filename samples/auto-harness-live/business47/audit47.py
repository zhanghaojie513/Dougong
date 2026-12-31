"""Public accounting audit and local receipt packaging. No network or model calls."""
import copy,zipfile
from grade47 import assess,total
from common47 import *

def verify(data,start,n):
    expected={(i,g,r) for i in range(6,6+n) for g in range(4) for r in range(2)}
    held=data['held']
    check(len(held)==len(expected) and {(r['index'],r['generation'],r['repeat']) for r in held}==expected,'paired design')
    for r in held+(data['train'] if start==0 else []):
        i=r['index']
        for j,b in enumerate(r['bills']):
            check(b['limit']==(8192,16384)[j] and b['key']==f"{i:02}-{r['generation']}-{r['repeat']}-{j}",'request')
        f=data['fixtures'][i-start]
        bits=r['bitmap']
        check(1<=len(r['bills'])<=2 and r['accepted']==bool(r['patch']),'attempt')
        if bits:check(f['old'] and len(bits)==len(f['old']) and not set(bits)-set('01'),'bits')
        check(r['passed']==bool(f['valid'] and bits and '0' not in bits),'score')
    check(encode(assess(data))==encode(data['summary']),'accounting')

def stripped(row):
    return {k:v for k,v in row.items() if k not in ('bitmap','passed')}

def combined():
    a=read(report/'report.json')
    b=read(report/'confirmation.json')
    supplement=read(report/'supplement.json')
    for data,start,public,hidden in [(a,0,'tasks','hidden'),(b,6,'confirm','private')]:
        tasks=read(home/(public+'.json'))
        for t,h,f in zip(tasks,read(home/(hidden+'.json')),data['fixtures'],strict=True):
            check(t['repo']==h['repo']==f['repo'] and t['base']==f['base'] and h['commit']==f['fix'],'task binding')
        selection=dict(model=data['model'],train=list(map(stripped,data['train'])),lessons=data['lessons'],
                       held=list(map(stripped,data['held'])))
        check(digest(selection)==data['selection'],'decision digest')
        verify(data,start,len(tasks)+start-6)
    check(a['selection']==supplement['selection'] and list(map(stripped,a['train']))==b['train']
          and a['lessons']==b['lessons'],'wave drift')
    for r,s in zip(a['train']+a['held'],supplement['scores'],strict=True):
        check(all(r[k]==s[k] for k in ('index','generation','repeat')),'scores')
        if r['bitmap']:check(r['bitmap']==s['bitmap'],'changed observed result')
        r.update(s)
    a.update(fixtures=supplement['fixtures'],summary=supplement['summary'])
    verify(a,0,7)
    latter=read(report/'supplement2.json')
    check(latter['selection']==b['selection'],'confirmation selection')
    for row in latter['scores']:
        r,=[v for v in b['held'] if all(v[k]==row[k] for k in ('index','generation','repeat'))]
        check(r['bitmap'] is None,'unexpected score change')
        r.update(row)
    b.update(fixtures=latter['fixtures'],summary=latter['summary'])
    verify(b,6,9)
    check(encode(total([x for r in b['held'] for x in r['bills']]))==encode(b['new_calls']),'new calls')
    data=copy.deepcopy(a)
    offset=len(a['fixtures'])-6
    data['fixtures'].extend(b['fixtures'])
    # File names are local to a dispatch directory. Keep global dispatch UUIDs unchanged.
    for row in copy.deepcopy(b['held']):
        row['index']+=offset
        for bill in row['bills']:bill['key']='confirm/'+bill['key']
        data['held'].append(row)
    check(len({f['repo'].lower().split('/')[0] for f in data['fixtures']})==len(data['fixtures']),'owner overlap')
    stats=assess(data)
    by_repo=[]
    for i,f in enumerate(data['fixtures'][6:],6):
        scores=[sum(r['passed'] for r in data['held'] if r['index']==i and r['generation']==g) for g in range(4)]
        by_repo.append(dict(repo=f['repo'],valid=f['valid'],correct=scores))
    valid=copy.deepcopy(data)
    valid['held']=[r for r in valid['held'] if valid['fixtures'][r['index']]['valid']]
    return dict(by_repo=by_repo,summary=stats,scorable=assess(valid),
        public={name:hashlib.sha256((report/name).read_bytes()).hexdigest()
                for name in ('report.json','confirmation.json','supplement.json','supplement2.json')})

def archive(write):
    files={}
    for d in (study,root/'confirm'):
        selection=read(d/'selection.json')
        names=['selection.json','seal.json','grade.json']
        rows=selection['held']
        keys=[]
        if d==study:
            rows=rows+selection['train']
            keys.extend(l['bill']['key'] for l in selection['lessons'])
            names.extend(f'wave{i}.json' for i in range(1,4))
        keys.extend(b['key'] for r in rows for b in r['bills'])
        check(set(keys)=={p.stem for p in d.glob('*.start')},'missing or extra dispatch')
        names.extend(k+ext for k in keys for ext in ('.start','.json'))
        files.update({d.name+'/'+n:d/n for n in names})
    for p in sorted(home.iterdir()):
        if p.suffix in ('.py','.json'):files['source/'+p.name]=p
    dest=root/'receipts.zip'
    if write and not dest.exists():
        with zipfile.ZipFile(dest,'x',compression=zipfile.ZIP_DEFLATED) as z:
            for n,p in files.items():z.write(p,n)
    with zipfile.ZipFile(dest) as z:
        check(z.namelist()==list(files),'members')
        for n,p in files.items():check(z.read(n)==p.read_bytes(),n)
    pin(report/'receipts.json',dict(count=len(files),sha256=hashlib.sha256(dest.read_bytes()).hexdigest()),write)

if __name__=='__main__':
    os.umask(0o077)
    check(sys.argv[1:] in (['public'],['record'],['local']),'mode')
    result=combined()
    pin(report/'combined.json',result,sys.argv[1]=='record')
    if sys.argv[1]!='public':archive(sys.argv[1]=='record')
    print(result['summary'])
