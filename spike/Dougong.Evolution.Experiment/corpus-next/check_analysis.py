"""Reject damaged baseline reports in memory, without provider calls or artifact mutation."""
import argparse,copy,json
from pathlib import Path
from unittest.mock import patch
import analyze_baseline

def check(directory):
 original=analyze_baseline.read
 mutations=[
  ('incomplete',directory/'report.json',lambda x:x.update(Complete=False)),
  ('wrong-corpus',directory/'manifest.json',lambda x:x.update(CorpusSet='original.v1')),
  ('candidate-used',directory/'manifest.json',lambda x:x.update(CandidateHash='0'*64)),
  ('changed-skill',directory/'manifest.json',lambda x:x.update(SkillHash='0'*64)),
  ('changed-catalog',directory/'manifest.json',lambda x:x.update(CatalogSha256='0'*64)),
  ('changed-order',directory/'report.json',lambda x:x['Trials'].reverse()),
  ('missing-trial',directory/'report.json',lambda x:x['Trials'].pop()),
  ('changed-profile',directory/'manifest-snapshot/repeat-2/model-profile.json',lambda x:x.update(Seconds=181)),
  ('changed-initial-tools',directory/'manifest-snapshot/repeat-2/repair/request-01.json',lambda x:x.update(Tools=[])),
 ]
 results=[]
 for name,target,mutate in mutations:
  def altered(path):
   data=original(path)
   if Path(path).resolve()==target.resolve():data=copy.deepcopy(data);mutate(data)
   return data
  with patch.object(analyze_baseline,'read',side_effect=altered):
   try:analyze_baseline.analyze(directory)
   except AssertionError:results.append({'Name':name,'Passed':True})
   else:results.append({'Name':name,'Passed':False})
 assert all(r['Passed'] for r in results),results
 (directory/'analysis-negative-checks.json').write_text(json.dumps(results,indent=2)+'\n')
 print('EXPANDED ANALYSIS CHECK:',len(results),'/',len(results))
if __name__=='__main__':
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('directory',type=Path);check(parser.parse_args().directory)
