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
      ('changed-calibration',batch/'diagnostic-plan.json',lambda x:x.update(CalibrationHash='0'*64)),
      ('changed-budget',batch/'workspace-gates/repeat-1/current/model-profile.json',lambda x:x.update(Seconds=181)),
      ('unexpected-compiler-guard',batch/'workspace-gates/repeat-1/current/model-profile.json',lambda x:x.update(CompilationPolicy='precommit-build-shared-two.v1')),
      ('unequal-final-grading',batch/'diagnostic-plan.json',lambda x:x.update(CommonVerificationAndGrading='arm-dependent')),
      ('unexpected-context-policy',batch/'workspace-gates/repeat-1/current/model-profile.json',lambda x:x.update(DiagnosticContextPolicy='compiler-code-context.v1')),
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
    base_text=Path.read_text
    target=batch/'workspace-gates/repeat-1/context/repair/session.jsonl'
    for name,change in [('changed-context-source-hash',lambda c:c.update(sourceHash='0'*64)),('changed-context-snippet',lambda c:c['snippets'][0].update(content='1: corrupted'))]:
        lines=base_text(target).splitlines();found=False
        for i,line in enumerate(lines):
            if not line or line.startswith('#'):continue
            record=json.loads(line)
            if record['Kind']!='ToolCallCompleted':continue
            payload=record['Payload'];content=json.loads(payload.get('content') or '{}');context=content.get('diagnosticContext')
            if context and context.get('status')=='available':
                change(context);payload['content']=json.dumps(content);lines[i]=json.dumps(record);found=True;break
        assert found,'Expected a real available context for negative replay checks'
        mutated='\n'.join(lines)+'\n'
        def altered_text(path,*args,**kwargs):return mutated if Path(path).resolve()==target.resolve() else base_text(path,*args,**kwargs)
        with patch.object(Path,'read_text',new=altered_text):
            try:analyze_baseline.analyze(batch)
            except AssertionError:results.append({'Name':name,'Passed':True})
            else:results.append({'Name':name,'Passed':False})
    assert all(r['Passed'] for r in results),results
    (batch/'analysis-negative-checks.json').write_text(json.dumps(results,indent=2)+'\n')
    print(f'DIAGNOSTIC CONTEXT ANALYSIS NEGATIVE CHECKS: {len(results)}/{len(results)}')
if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('batch',type=Path);a=p.parse_args();check(a.batch)
