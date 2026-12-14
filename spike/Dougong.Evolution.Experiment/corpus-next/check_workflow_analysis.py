"""Negative checks on reminder-only workflow comparison, without provider calls."""
import argparse,copy,json
from pathlib import Path
from unittest.mock import patch
import analyze_workflow_ablation

def check(batch):
    original=analyze_workflow_ablation.read
    mutations=[
        ('incomplete',batch/'report.json',lambda x:x.update(Complete=False)),
        ('changed-order',batch/'report.json',lambda x:x['Trials'].reverse()),
        ('missing-trial',batch/'report.json',lambda x:x['Trials'].pop()),
        ('changed-skill',batch/'manifest.json',lambda x:x.update(SkillHash='0'*64)),
        ('changed-policy',batch/'manifest.json',lambda x:x.update(CompileFirstWorkflowHash='0'*64)),
        ('changed-runner',batch/'manifest.json',lambda x:x.update(RunnerHash='0'*64)),
        ('changed-budget',batch/'workspace-gates/repeat-1/compile-first/model-profile.json',lambda x:x.update(Seconds=181)),
        ('changed-tool-schema',batch/'workspace-gates/repeat-1/compile-first/repair/request-01.json',lambda x:x.update(Tools=[])),
        ('changed-actual-reminder',batch/'workspace-gates/repeat-1/compile-first/repair/request-01.json',lambda x:x['Messages'][-1].update(Text='different advice')),
    ]
    results=[]
    for name,target,mutate in mutations:
        def altered(path):
            value=original(path)
            if Path(path).resolve()==target.resolve():value=copy.deepcopy(value);mutate(value)
            return value
        with patch.object(analyze_workflow_ablation,'read',side_effect=altered):
            try:analyze_workflow_ablation.analyze(batch)
            except AssertionError:results.append({'Name':name,'Passed':True})
            else:results.append({'Name':name,'Passed':False})
    assert all(r['Passed'] for r in results),results
    (batch/'analysis-negative-checks.json').write_text(json.dumps(results,indent=2)+'\n')
    print('WORKFLOW ANALYSIS NEGATIVE CHECKS:',len(results),'/',len(results))

if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('batch',type=Path);check(parser.parse_args().batch)
