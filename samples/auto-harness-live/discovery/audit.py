"""Verify original AgentHost evidence before advancing an independent discovery study."""
from pathlib import Path
import sys,hashlib,json
if not __debug__:raise ValueError('Assertions required')
def read(f):return json.loads(f.read_bytes())
def sha(f):return hashlib.sha256(f.read_bytes()).hexdigest()
d=Path(sys.argv[1]).resolve()
from lineage import verify
verify(d)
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
 f,=d.glob('.dougong-desktop/auto-harness/service/*/repository-'+mode+'/'+pin+'/'+k+('/candidate' if mode=='memory' else '/baseline')+'/run.json')
 req,=f.parent.glob('request-*.json')
 assert req.name=='request-1.json' and not list(f.parent.glob('invalid-*.json'))
 r=read(req)
 assert r['id']==k and r['firstOnly'] and r['coordinated'] and not r['flow'] and not r['boundary'] and r['reuse']==(mode=='memory') and r['dispatch'] not in seen
 seen.add(r['dispatch'])
 assert len(r['edits'])==1 and r['modelSeconds']>0
 assert t['Discover'] and not t['Locations'] and not t['Plan']['AllowedFiles']
 sites=read(f.parent/'sites.json')
 assert len(sites)>1
 edit=r['edits'][0]
 required={'expression','policy'} if mode=='cold' else {'expression'}
 assert set(edit) in (required|{'site'},required) and 0<=edit.get('site',0)<len(sites)
 assert r['lessons']==read(f)['lessons']
 if mode=='cold':assert not r['lessons'] and '_prior(' not in edit['policy']
 else:
  cold,=d.glob('.dougong-desktop/auto-harness/service/*/repository-cold/'+pin+'/'+k+'/baseline/sites.json')
  assert read(cold)==sites
  assert len(r['lessons'])==1
  lesson,=[h for h in read(d/'batch.json')['Experience'] if h['Commit']==r['lessons'][0]]
  assert lesson['Summary'] not in t['Problem'] and not all(lesson['Before']) and all(lesson['After'])
  diff=Path(read(f)['validation']['directory'])/'candidate.diff'
  bound=read(f.parent/'constraint.json')['boundLimit']
  assert bound and bound in t['Problem'] and '+        return _prior(ctx, '+bound+', thunk)' in diff.read_text()
  assert all('+    '+x.rstrip() in diff.read_text() for x in lesson['Change'].splitlines() if x.strip())
  print(k,'retrieved',lesson['Commit'][:8],'adjusted',bound)
 source=f
 run=read(f)
 v=run['validation'];w=Path(v['directory'])
 assert w.parent==f.parent and v['baseCommit']==t['Plan']['BaseCommit']
 assert run['id']==k and run['reuse']==(mode=='memory') and 0<run['seconds']<=420
 assert len(run['bills'])==1 and all(x>0 for x in run['bills'])
 assert run['bills']==[read(source.parent/f'request-{i+1}.json')['usage']['tokens'] for i in range(len(run['bills']))]
 assert {l[6:] for l in (w/'candidate.diff').read_text().splitlines() if l.startswith('+++ b/')}=={sites[edit.get('site',0)]['path']}
 assert sha(w/'candidate.diff').upper()==v['patchHash']
 x,y=[read(Path(c['logPath'])) for c in v['checks']]
 assert not any(a['timedOut'] or a['truncated'] for a in (x,y))
 assert x['exitCode']==10 and json.loads(x['output'])==truth[k]['before']
 bits=json.loads(y['output'])
 assert len(bits)==len(truth[k]['before']) and all(type(a)==bool for a in bits)
 assert y['exitCode']==(0 if all(bits) else 10) and (v['outcome']==0)==all(bits)
 receipt=d/'wall'/(k+'-'+mode)
 timing=read(receipt.with_suffix('.json'))
 assert timing['start']==int(receipt.with_suffix('.start').read_text()) and timing['id']==k and timing['digest']==pin
 assert timing['status']==0 and timing['reuse']==(mode=='memory')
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
  assert any(not u[0] and v[0] for u,v in zip(a,b))
 assert y[0]==len(group)
 lost=[(t['Id'],i) for t,r,s in zip(group,a,b) for i,(p,q) in enumerate(zip(r[-1],s[-1])) if p and not q]
 assert not lost,lost
 assert y[0]>=x[0]+(.05*len(group) if label=='dev' else 0)
 assert y[2]<=x[2]*1.25 and y[3]<=1.5*x[3]
 if label=='dev':assert x[0]<=7
 if label=='transfer':assert all(s[0] and s[3]<=1.5*r[3] and s[2]<=1.25*r[2] for r,s in zip(a,b))
