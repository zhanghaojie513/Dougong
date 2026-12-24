from pathlib import Path
import json,hashlib,sys,zipfile
d=Path(sys.argv[1])
def sha(data):return hashlib.sha256(data).hexdigest()
files=[d/'seal.json']
for p,h in json.loads(files[0].read_bytes()).items():
    f=Path(p)
    if sha(f.read_bytes())!=h:raise ValueError(p)
    files.append(f)
patterns=['repository-*/*/*/candidate','repository-cold/*/*/baseline']
for folder in (x for pattern in patterns for x in d.glob('.dougong-desktop/auto-harness/service/*/'+pattern)):
    files.extend(p for p in folder.glob('*') if p.is_file())
    files.extend(p for p in folder.glob('*/*') if p.is_file())
files.extend((d/'policy-store').rglob('*.json'))
files.extend(d.glob('*.log'))
files.extend((d/"wall").glob("*"))
files.extend(d.glob("ablation.json"))
files.extend(p for p in (d/'connection-evidence').rglob('*') if p.is_file())
with zipfile.ZipFile(d.parent/(d.name+'-evidence.zip'),'x',zipfile.ZIP_DEFLATED) as z:
    hashes={}
    for f in sorted(files):
        if f.is_symlink() or 'provider' in f.name.lower():raise ValueError(f)
        name=str(f).removeprefix('../')
        data=f.read_bytes()
        hashes[name]=sha(data)
        z.writestr(name,data)
    z.writestr('checksums.json',json.dumps(hashes,indent=2))
print(len(files),sha((d.parent/(d.name+'-evidence.zip')).read_bytes()))
