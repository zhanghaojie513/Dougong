"""Read-only, batch-specific audit. Does not start tasks or modify a claim."""
import hashlib
import json
from pathlib import Path

repo = Path(__file__).resolve().parents[3]
root = repo/'artifacts/auto-harness-boundary/batch-1'

def load(path):
    return json.loads(path.read_bytes())

def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest().upper()

plan = load(root/'plan.json')
assert digest(root/'runner.dll') == plan['Runner']
assert digest(root/'catalog.json') == plan['Catalog']
assert plan['Catalog'] == digest(Path(__file__).resolve().parent.parent/'corpus-boundary/catalog.json')
arms = {plan[k]['ContentHash']: k for k in ('original','candidate')}
tasks = {t['Id'] for t in plan['plan']['DevelopmentTasks']}
assert tasks == {'wordmark-space','clip-head'}
results = {arm:{} for arm in arms.values()}
journal = load(next(root.glob('bundles/runs/*/*.json')))
assert journal['stage']=='finished' and len(journal['trials'])==4
for trial in sorted((root/'trials').iterdir()):
    request = load(trial/'request.json')
    arm = arms[request['Version']['ContentHash']]
    task = request['TaskId']
    assert task in tasks and task not in results[arm]
    assert request['RunId']==journal['id'] and request['TrialId']==trial.name
    host = load(trial/'host-result.json')['Result']
    handoff = load(trial/'submission.json')
    assert host['Completed'] and handoff['SubmissionDecision']['Accepted']
    assert handoff['SourceHash']==digest(trial/'handoff/source.cs')==handoff['SubmissionDecision']['SourceHash']
    assert handoff['ElapsedSeconds']<=420
    transports = sorted((trial/'repair').rglob('transport-*.json'))
    assert 1<=len(transports)<=12
    count=0
    for path in transports:
        r=load(path)
        assert r['HasTerminalSignal'] and r['HttpStatus']==200 and r['SentThinkingType']=='disabled'
        assert r['RequestedMaxTokens'] in (8192,256)
        snapshots=r['UsageSnapshots']
        assert len(snapshots)>=2 and 'output_tokens' in snapshots[-1]
        usage={k:v for snapshot in snapshots for k,v in snapshot.items()}
        count+=usage['input_tokens']+usage['output_tokens']+usage.get('cache_creation_input_tokens',0)+usage.get('cache_read_input_tokens',0)
    metrics=host['Metrics']
    assert metrics['Usage']==dict(Tokens=count,Cost=None,Currency='PLAN')
    assert host['Passed']==all(c['Passed'] for c in host['Checks'])==bool(metrics['Quality'])
    probes=[load(p) for p in trial.glob('probe-*.json')]
    assert (1<=len(probes)<=2) if arm=='candidate' else not probes
    if probes:
        assert any(p['hash']==handoff['SourceHash'] for p in probes)
        assert all(p['split']=='probe' for p in probes)
    results[arm][task]=dict(passed=host['Passed'],seconds=metrics['ElapsedSeconds'],tokens=count,
        requests=len(transports),checks={c['Name']:c['Passed'] for c in host['Checks']})
for group in results.values():
    assert set(group)==tasks
def total(key,arm):
    return sum(record[key] for record in results[arm].values())
ratios={k:total(k,'candidate')/total(k,'original') for k in ['tokens','seconds']}
regressions=[(t,k) for t in tasks for k,v in results['original'][t]['checks'].items() if v and not results['candidate'][t]['checks'].get(k)]
assert regressions==[('wordmark-space','public/zero-height')]
assert total('passed','candidate')==total('passed','original')==1
assert ratios['seconds']>1.5 and ratios['tokens']>1.25
final=load(root/'result.json')
assert final['outcome']=='NoImprovement' and final['Active']['Revision']==1 and final['Active']['Version']==plan['original']
assert final['tokens']==sum(total('tokens',arm) for arm in results)==journal['tokens']
assert not any((root/'bundles/evaluations').rglob('*.json'))
assert not any((root/f).exists() for f in ['reserved.started','receipt.json','delivery','boundary.zip'])
assert not (repo/'artifacts/evolution-sdk/history/reserved-expanded-validation.claim.json').exists()
print(json.dumps(dict(results=results,ratios=ratios,regressions=regressions,outcome=final['outcome']),indent=2))
