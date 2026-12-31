"""Independent replication. Load only the pinned training wave, never prior holdout scores."""
from common47 import *
import grade47 as g
import evolve47 as e
import concurrent.futures,fcntl
dest=root/'confirm'

def confirm(mode):
    first=read(home/'tasks.json')
    extra=read(home/'confirm.json')
    tasks=first[:6]+extra
    check(len({t['repo'].split('/')[0].lower() for t in first+extra})==len(first+extra),'owner overlap')
    wave=read(study/'wave3.json')
    check(len(wave['lessons'])==3 and [t['index'] for t in wave['train']]==list(range(6)),'development only')
    e.tasks=tasks
    e.study=dest
    e.sources=[source(t,t['base']) for t in tasks]
    e.original=[probe(src,t['public']) for src,t in zip(e.sources,tasks)]
    for t,v in zip(tasks,e.original):
        check(v and encode(v[0])!=encode(t['expected'][0]) and encode(v[1])==encode(t['expected'][1]),t['repo'])
    stamp=dict(prior=e.seal(),wave=digest(wave),parents=list(map(digest,e.sources)),
               files={p:hashlib.sha256((home/p).read_bytes()).hexdigest()
                      for p in ('confirm47.py','confirm.json','private.json')})
    pin(dest/'seal.json',stamp,mode=='seal')
    if mode=='seal':return
    write=mode=='run'
    memories=['']+[l['memory'] for l in wave['lessons']]
    data=dict(**wave,held=[],model=e.model)
    patches={}
    with concurrent.futures.ThreadPoolExecutor(4) as pool:
        for rep in range(2):
            jobs=[(i,(j+i+rep*2)%4,rep) for i in range(6,len(tasks)) for j in range(4)]
            for row,code,_ in pool.map(lambda a:e.attempt(*a,memories[a[1]],write),jobs):
                if code:patches[row['index'],row['patch']]=code
                data['held'].append(row)
    check(sum(len(r['bills']) for r in data['held'])==len(list(dest.glob('*.start'))),'intents')
    pin(dest/'selection.json',data,write)
    data['selection']=digest(data)
    refs=[g.fixture(i,t,b) for i,(t,b) in enumerate(zip(extra,read(home/'private.json'),strict=True))]
    data['fixtures']=[r[0] for r in refs]
    for row in data['held']:
        i=row['index']
        meta,xs,truth=refs[i-6]
        code=patches.get((i,row['patch']))
        bitmap=g.bits(probe(code,xs),truth) if code else None
        row.update(bitmap=bitmap,passed=bool(meta['valid'] and bitmap=='1'*len(xs)))
    data['summary']=g.assess(data)
    data['new_calls']=g.total([b for r in data['held'] for b in r['bills']])
    pin(dest/'grade.json',data,write)
    path=report/'confirmation.json'
    if write and not path.exists():path.write_text(json.dumps(data,indent=2)+'\n')
    check(encode(read(path))==encode(data),'report')
    print(data['summary'])
    for f in data['fixtures']:print(f['repo'],f['valid'],f['old'])
if __name__=='__main__':
    os.umask(0o077)
    check(sys.argv[1:] in (['seal'],['run'],['audit']),'mode')
    dest.mkdir(exist_ok=True)
    with (dest/'lock').open('a') as lock:
        fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
        confirm(sys.argv[1])
