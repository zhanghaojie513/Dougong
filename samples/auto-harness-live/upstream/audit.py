"""Verify original AgentHost evidence before advancing an independent upstream study."""
from pathlib import Path
import sys,hashlib,json,re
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
for t in rows:
 assert t['SymptomOnly'] and t['Upstream'] and not t['Locations'] and not t['Plan']['AllowedFiles']
 for g in truth[t['Id']]['groups']:
  assert not re.search(r'\b'+re.escape(g['api'])+r'\b',t['Problem'],re.I)
  assert g['path'] not in t['Problem']
seen=set()
history=read(d/'batch.json')['Experience']
training=read(d/'training.json')
assert len(history)==len(training)
for h,g in zip(history,training):
 assert h['Commit']==g['fix'] and h['Before']==g['bits'] and not all(g['bits']) and all(h['After'])
assert not {h['Commit'] for h in history}.intersection(g['fix'] for v in truth.values() for g in v['groups'])
def measure(t,mode):
 k=t['Id']
 f,=d.glob('.dougong-desktop/auto-harness/service/*/repository-'+mode+'/'+pin+'/'+k+('/candidate' if mode=='memory' else '/baseline')+'/run.json')
 req,=f.parent.glob('request-*.json')
 assert req.name=='request-1.json' and not list(f.parent.glob('invalid-*.json'))
 assert not list(f.parent.glob('*failure.json')) and not (f.parent/'interruption.json').exists()
 r=read(req)
 if any(Path(x).name=='run_paired.py' for x in read(d/'seal.json')):
  assert read(f.parent/'intent-1.json')==dict(id=k,reuse=mode=='memory',digest=pin,attempt=1,dispatch=r['dispatch'])
 assert r['id']==k and r['firstOnly'] and r['coordinated'] and not r['flow'] and not r['boundary'] and r['reuse']==(mode=='memory') and r['dispatch'] not in seen
 seen.add(r['dispatch'])
 assert len(r['edits'])==1 and r['modelSeconds']>0
 assert t['Upstream'] and not t['Locations'] and not t['Plan']['AllowedFiles']
 sites=read(f.parent/'sites.json')
 assert sites and r['lessons']==read(f)['lessons']
 if mode=='cold':assert not r['lessons']
 else:
  cold,=d.glob('.dougong-desktop/auto-harness/service/*/repository-cold/'+pin+'/'+k+'/baseline/sites.json')
  assert read(cold)==sites
  assert set(r['lessons'])<={h['Commit'] for h in read(d/'batch.json')['Experience']}
 source=f
 run=read(f)
 v=run['validation'];w=Path(v['directory'])
 assert w.parent==f.parent and v['baseCommit']==t['Plan']['BaseCommit']
 assert run['id']==k and run['reuse']==(mode=='memory') and 0<run['seconds']<=420
 assert len(run['bills'])==1 and all(x>0 for x in run['bills'])
 assert run['bills']==[read(source.parent/f'request-{i+1}.json')['usage']['tokens'] for i in range(len(run['bills']))]
 assert {l[6:] for l in (w/'candidate.diff').read_text().splitlines() if l.startswith('+++ b/')}<={site['path'] for site in sites}
 assert sha(w/'candidate.diff').upper()==v['patchHash']
 if len(v['checks'])!=2:
  raise ValueError(f"{k} {mode}: incomplete behavior evidence ({v['reason']}); no promotion")
 x,y=[read(Path(c['logPath'])) for c in v['checks']]
 assert not any(a['timedOut'] or a['truncated'] for a in (x,y))
 assert x['exitCode']==10 and json.loads(x['output'])==truth[k]['before']
 bits=json.loads(y['output'])
 assert len(bits)==len(truth[k]['before']) and all(type(a)==bool for a in bits)
 assert y['exitCode']==(0 if all(bits) else 10) and (v['outcome']==0)==all(bits)
 receipt=d/'wall'/(k+'-'+mode)
 timing=read(receipt.with_suffix('.json'))
 assert timing['start']==int(receipt.with_suffix('.start').read_text()) and timing['id']==k and timing['digest']==pin
 assert timing.get('state')=='completed' and not timing.get('hostError') and timing['status']==0 and timing['reuse']==(mode=='memory')
 elapsed=timing['seconds']
 assert elapsed==(timing['end']-timing['start'])/1e9 and run['seconds']<=elapsed<=420
 return [int(all(bits)),sum(bits),sum(run['bills']),elapsed,bits]
def total(a):return [sum(r[i] for r in a) for i in range(4)]
for label,group in [('dev',rows[:10]),('held',rows[10:min(12,n)]),('transfer',rows[12:n])]:
 if not group:continue
 a,b=[[measure(t,arm) for t in group] for arm in ['cold','memory']]
 x,y=total(a),total(b)
 print(label,x,y)
 if label=='dev':
  def used(t):
   f,=d.glob('.dougong-desktop/auto-harness/service/*/repository-memory/'+pin+'/'+t['Id']+'/candidate/request-1.json')
   return bool(read(f)['lessons'])
  assert any(not u[0] and v[0] and used(t) for t,u,v in zip(group,a,b)), 'No observed gain on a retrieved lesson'
 assert y[0]==len(group)
 lost=[(t['Id'],i) for t,r,s in zip(group,a,b) for i,(p,q) in enumerate(zip(r[-1],s[-1])) if p and not q]
 assert not lost,lost
 assert y[0]>=x[0]+(.05*len(group) if label=='dev' else 0)
 assert y[2]<=x[2]*1.25 and y[3]<=1.5*x[3]
 if label=='dev':assert x[0]<=7
 if label=='transfer':assert all(s[0] and s[3]<=1.5*r[3] and s[2]<=1.25*r[2] for r,s in zip(a,b))
