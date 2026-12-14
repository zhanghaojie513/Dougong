"""Check only real pinned historical controls; never invokes a provider."""
import argparse,importlib.util,json,hashlib,subprocess,sys,uuid
from pathlib import Path
from datetime import datetime,timezone
base=Path(__file__).resolve().parent;root=base.parents[2]
spec=importlib.util.spec_from_file_location('prior_controls',base.parent/'corpus/check_corpus.py');m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m);m.CORPUS=base

def main():
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--split',choices=['development','all'],default='development');args=parser.parse_args()
 data=(base/'catalog.json').read_bytes();catalog=json.loads(data);tasks=catalog['Tasks']
 assert len(tasks)==6 and sum(t['Split']=='development' for t in tasks)==4 and sum(t['Split']=='validation' for t in tasks)==2
 assert len({t['After'] for t in tasks})==len({t['TargetBefore']['Path'] for t in tasks})==6
 assert all(len({t['Split'] for t in tasks if t['Family']==family})==1 for family in {t['Family'] for t in tasks})
 old=json.loads((base.parent/'corpus/catalog.json').read_text());excluded={t['TargetBefore']['Path'] for t in old['Tasks']}|{'src/Dougong.Agent/SkillDiscovery.cs'}
 assert not excluded.intersection({p['Path'] for t in tasks for p in [t['TargetBefore'],*t['SupportFiles']]})
 for t in tasks:
  assert m.git('rev-parse',t['After']+'^').decode().strip()==t['Before']
  assert m.digest((base/t['Driver']).read_bytes())==t['DriverSha256']
  for dep in t['SupportFiles']:assert m.source(t['Before'],dep)==m.source(t['After'],dep)
 output=root/'artifacts/evolution'/(datetime.now(timezone.utc).strftime('%Y%m%d-%H%M%S')+'-expanded-controls-'+uuid.uuid4().hex[:8]);output.mkdir(parents=True)
 (output/'catalog.json').write_bytes(data)
 report={'Schema':'expanded-controls.v1','CatalogHash':m.digest(data),'ModelCalls':0,'Split':args.split,'Repeats':2,'Complete':False,'Tasks':[]}
 print('EXPANDED CONTROLS:',output,flush=True)
 try:
  for t in tasks:
   if args.split=='all' or t['Split']==args.split:
    report['Tasks'].append(m.check_task(t,output,2));(output/'report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n')
  report['Complete']=True;report['Passed']=all(t['Passed'] for t in report['Tasks'])
 except Exception as e:report['Passed']=False;report['Error']=type(e).__name__+': '+str(e)
 (output/'report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n');print('EXPANDED CONTROL RESULT:',report['Passed'],flush=True)
 return 0 if report['Passed'] else 2
if __name__=='__main__':raise SystemExit(main())
