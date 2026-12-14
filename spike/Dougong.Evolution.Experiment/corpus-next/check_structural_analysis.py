"""Negative checks on structural tool comparison, without provider calls."""
import argparse,copy,json
from pathlib import Path
from unittest.mock import patch
import analyze_structural_tools

def check(batch):
    original=analyze_structural_tools.read
    mutations=[
        ('incomplete',batch/'report.json',lambda x:x.update(Complete=False)),
        ('changed-order',batch/'report.json',lambda x:x['Trials'].reverse()),
        ('missing-trial',batch/'report.json',lambda x:x['Trials'].pop()),
        ('changed-skill',batch/'manifest.json',lambda x:x.update(SkillHash='0'*64)),
        ('changed-policy',batch/'manifest.json',lambda x:x.update(PrecommitCompilationPolicyHash='0'*64)),
        ('changed-runner',batch/'manifest.json',lambda x:x.update(RunnerHash='0'*64)),
        ('changed-budget',batch/'workspace-gates/repeat-1/precommit-build/model-profile.json',lambda x:x.update(Seconds=181)),
        ('changed-tool-schema',batch/'workspace-gates/repeat-1/precommit-build/repair/request-01.json',lambda x:x.update(Tools=[])),
        ('changed-actual-reminder',batch/'workspace-gates/repeat-1/precommit-build/repair/request-01.json',lambda x:x['Messages'][-1].update(Text='different advice')),
    ]
    mutations.extend([
        ('changed-duplicate-tools',batch/'workspace-gates/repeat-1/precommit-build/repair/request-01.json',lambda x:x['AdditionalProperties'].update({'dougong.toolDeclarations':[]})),
        ('changed-pending-reminder',batch/'resource-base/repeat-2/precommit-build/repair/request-10.json',lambda x:x['Messages'][-1].update(Text='different pending advice')),
    ])
    ledger=next(iter(sorted(batch.glob('*/repeat-*/precommit-build/candidate-compile/build-*.json'))),None)
    if ledger is not None:mutations.append(('changed-precommit-candidate-hash',ledger,lambda x:x.update(CandidateHash='0'*64)))
    results=[]
    for name,target,mutate in mutations:
        def altered(path):
            value=original(path)
            if Path(path).resolve()==target.resolve():value=copy.deepcopy(value);mutate(value)
            return value
        with patch.object(analyze_structural_tools,'read',side_effect=altered):
            try:analyze_structural_tools.analyze(batch)
            except AssertionError:results.append({'Name':name,'Passed':True})
            else:results.append({'Name':name,'Passed':False})
    assert all(r['Passed'] for r in results),results
    (batch/'analysis-negative-checks.json').write_text(json.dumps(results,indent=2)+'\n')
    print('STRUCTURAL ANALYSIS NEGATIVE CHECKS:',len(results),'/',len(results))

if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('batch',type=Path);check(parser.parse_args().batch)
