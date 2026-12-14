"""Negative audit checks for the revised development baseline; no provider calls."""
import argparse,copy,json
from pathlib import Path
from unittest.mock import patch
import analyze as analyze_baseline

def check(batch):
    analyze_baseline.analyze(batch)
    original=analyze_baseline.read
    mutations=[
      ('incomplete',batch/'report.json',lambda x:x.update(Complete=False)),
      ('missing-trial',batch/'report.json',lambda x:x['Trials'].pop()),
      ('changed-order',batch/'report.json',lambda x:x['Trials'].reverse()),
      ('changed-skill',batch/'manifest.json',lambda x:x.update(SkillHash='0'*64)),
      ('changed-calibration',batch/'final-request-plan.json',lambda x:x.update(CalibrationHash='0'*64)),
      ('changed-budget',batch/'workspace-gates/repeat-1/current/model-profile.json',lambda x:x.update(Seconds=181)),
      ('unexpected-compiler-guard',batch/'workspace-gates/repeat-1/current/model-profile.json',lambda x:x.update(CompilationPolicy='precommit-build-shared-two.v1')),
      ('unequal-final-grading',batch/'final-request-plan.json',lambda x:x.update(CommonVerificationAndGrading='arm-dependent')),
      ('unexpected-final-policy',batch/'workspace-gates/repeat-1/current/model-profile.json',lambda x:x.update(FinalRequestPolicy='last-request-submit-only.v1')),
      ('automatic-submission',batch/'final-request-plan.json',lambda x:x.update(AutomaticSubmission=True)),
      ('changed-reminder',batch/'workspace-gates/repeat-1/current/repair/request-01.json',lambda x:x['Messages'][-1].update(Text='unexpected')),
    ]
    results=[]
    for name,target,mutate in mutations:
        def altered(path):
            value=original(path)
            if Path(path).resolve()==target.resolve():value=copy.deepcopy(value);mutate(value)
            return value
        with patch.object(analyze_baseline,'read',side_effect=altered):
            try:analyze_baseline.analyze(batch)
            except AssertionError:results.append({'Name':name,'Passed':True})
            else:results.append({'Name':name,'Passed':False})
    assert all(r['Passed'] for r in results),results
    (batch/'analysis-negative-checks.json').write_text(json.dumps(results,indent=2)+'\n')
    print(f'FINAL REQUEST ANALYSIS NEGATIVE CHECKS: {len(results)}/{len(results)}')
if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('batch',type=Path);a=p.parse_args();check(a.batch)
