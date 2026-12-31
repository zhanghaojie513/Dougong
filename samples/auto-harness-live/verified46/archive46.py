"""Package an explicit allowlist of receipts. No provider settings, headers or environment."""
import zipfile
from cascade import *

def paths():
    keys=[f'{m}-{rep}-{i:02}' for m in range(2) for rep in range(2) for i in range(6*rep,16)]
    names=[k+ext for k in keys for ext in ('.json','.start')]
    names += [f'parent-{i}.json' for i in range(16)]
    names += [f'{m}-{kind}.json' for m in range(2) for kind in ('wave-0','wave-2','wave-4','selection','sdk')]
    names += ['seal.json','decisions.json','routing.json','report.json','challenge.json']
    files={'study/'+n:run/n for n in names}
    files['jsc']=root/'jsc'
    for name in ('bench.py','evaluate.py','live.py','grade46.py','cascade.py','replay_sdk.py','challenge.py',
                 'engines.swift','runner.cjs','tasks.json','blind.json','package.json','package-lock.json'):
        files['source/'+name]=here/name
    return files

def main(write):
    report=read(archive/'report.json')
    pin(run/'routing.json',plan(report['results']),False)
    data=dict(cascade=summary(report),stress=read(run/'challenge.json'),sdk=[read(run/f'{m}-sdk.json') for m in range(2)])
    path=archive/'extra.json'
    if write and not path.exists():path.write_text(json.dumps(data,indent=2)+'\n')
    check(encode(read(path))==encode(data),'extras')
    files=paths()
    dest=root/'receipts.zip'
    if write and not dest.exists():
        with zipfile.ZipFile(dest,'x',compression=zipfile.ZIP_DEFLATED) as z:
            for key,p in files.items():z.write(p,key)
    with zipfile.ZipFile(dest) as z:
        check(z.namelist()==list(files),'archive members')
        for key,p in files.items():check(z.read(key)==p.read_bytes(),key)
    pin(archive/'receipts.json',dict(count=len(files),sha256=sha(dest.read_bytes()),
        public={n:sha((archive/n).read_bytes()) for n in ['report.json','extra.json']}),write)

if __name__=='__main__':
    os.umask(0o077)
    check(sys.argv[1:] in (['record'],['audit']),'mode')
    main(sys.argv[1]=='record')
