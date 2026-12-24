"""Verify original AgentHost evidence before advancing an independent paired study."""
from pathlib import Path
import sys,hashlib,json
if not __debug__:raise ValueError('Assertions required')
def read(f):return json.loads(f.read_bytes())
def sha(f):return hashlib.sha256(f.read_bytes()).hexdigest()
d=Path(sys.argv[1]).resolve()
n=int(sys.argv[2])
assert n in (10,12,14)
assert sha(d/'seal.json')==sys.argv[3].lower()
for path,h in read(d/'seal.json').items():
 assert sha(Path(path))==h,path
pin=sha(d/'batch.json').upper()
rows=read(d/'batch.json')['Tasks']
truth=read(d/'reference.json')
assert len(rows)==14 and len(set(r['Id'] for r in rows))==14
seen=set()
def measure(t,mode):
 k=t['Id']
 f,=d.glob('.dougong-desktop/auto-harness/service/*/repository-'+mode+'/'+pin+'/'+k+'/candidate/run.json')
 req,=f.parent.glob('request-*.json')
 assert req.name=='request-1.json' and not list(f.parent.glob('invalid-*.json'))
 r=read(req)
 assert r['id']==k and r['firstOnly'] and r['boundary']==(mode=='boundary') and r['dispatch'] not in seen
 seen.add(r['dispatch'])
 assert len(r['edits'])==1 and r['modelSeconds']>0
 source=f
 run=read(f)
 v=run['validation'];w=Path(v['directory'])
 assert w.parent==f.parent and v['baseCommit']==t['Plan']['BaseCommit']
 assert run['id']==k and run['reuse'] and 0<run['seconds']<=420
 assert len(run['bills'])==1 and all(x>0 for x in run['bills'])
 assert run['bills']==[read(source.parent/f'request-{i+1}.json')['usage']['tokens'] for i in range(len(run['bills']))]
 assert {l[6:] for l in (w/'candidate.diff').read_text().splitlines() if l.startswith('+++ b/')}==set(t['Locations'])
 assert sha(w/'candidate.diff').upper()==v['patchHash']
 x,y=[read(Path(c['logPath'])) for c in v['checks']]
 assert not any(a['timedOut'] or a['truncated'] for a in (x,y))
 assert x['exitCode']==10 and json.loads(x['output'])==truth[k]['before']
 bits=json.loads(y['output'])
 assert len(bits)==len(truth[k]['before']) and all(type(a)==bool for a in bits)
 assert y['exitCode']==(0 if all(bits) else 10) and (v['outcome']==0)==all(bits)
 return [int(all(bits)),sum(bits),sum(run['bills']),run['seconds'],bits]
def total(a):return [sum(r[i] for r in a) for i in range(4)]
for label,group in [('dev',rows[:10]),('held',rows[10:min(12,n)]),('transfer',rows[12:n])]:
 if not group:continue
 a,b=[[measure(t,arm) for t in group] for arm in ['first','boundary']]
 x,y=total(a),total(b)
 print(label,x,y)
 assert y[0]==len(group)
 lost=[(t['Id'],i) for t,r,s in zip(group,a,b) for i,(p,q) in enumerate(zip(r[-1],s[-1])) if p and not q]
 assert not lost,lost
 assert y[0]>=x[0]+(.05*len(group) if label=='dev' else 0)
 assert y[2]<=x[2]*1.25 and y[3]<=1.5*x[3]
 if label=='dev':assert x[0]<=7
 if label=='transfer':assert all(s[0] and s[3]<=1.5*r[3] and s[2]<=1.25*r[2] for r,s in zip(a,b))
