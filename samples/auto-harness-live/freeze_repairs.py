"""Take every submitted development baseline, independent of correctness. No private scores used for selection."""
import json,sys,shutil,hashlib
from pathlib import Path
def sha(s):return hashlib.sha256(s.encode()).hexdigest().upper()
def read(f):return json.loads(f.read_bytes())
base,out=map(Path,sys.argv[1:])
meta=read(base/'freeze.json')
assert sha((base/'manifest.json').read_text())==meta['digest']
f,=(base/'.dougong-desktop/auto-harness/service').glob('*/store/runs/*/journal.json')
j=read(f)
assert j['stage']=='finished'
out.mkdir()
snapshots=[]
for task,split in zip(read(base/'manifest.json'),meta['split']):
    if split!='development':continue
    t,=[t for t in j['trials'] if t['taskId']==sha(sha(task['Id'])) and t['version']==j['result']['original']]
    r=t['result']
    if not any(c['name']=='source' and c['passed'] for c in r['checks']):continue
    files=read(f.parents[3]/'projects'/(r['evidenceId']+'.json'))
    assert files.keys()==task['Files'].keys()
    task['Files']=files
    snapshots.append(task)
for name in ['links','tool-history','recovery-training']:
    shutil.copyfile(base/(name+'.json'),out/(name+'.json'))
(out/'manifest.json').write_text(json.dumps(snapshots))
(out/'freeze.json').write_text(json.dumps(dict(parent=j['id'],digest=sha((out/'manifest.json').read_text()))))
