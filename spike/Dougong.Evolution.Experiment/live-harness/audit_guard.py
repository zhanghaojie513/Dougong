"""Read-only, batch-specific audit. Does not start tasks or modify a claim."""
import hashlib
import sys
import json
from pathlib import Path

repo = Path(__file__).resolve().parents[3]
batch = sys.argv[1] if len(sys.argv)>1 else '3'
folder, expected = {
    '8':('corpus-read-first',{'cursor-view','display-info'}),
    '3':('corpus-guard',{'schema-union','panel-unknown'}),
    '4':('corpus-actions',{'retain-window','provider-append'}),
    '7':('corpus-surface',{'handle-lifecycle','diagnostic-stage'}),
    '6':('corpus-transaction',{'wire-fields','theme-freeze'}),
    '7':('corpus-surface',{'handle-lifecycle','diagnostic-stage'}),
    '5':('corpus-directed',{'message-cost','unknown-effects'}),
    '7':('corpus-surface',{'handle-lifecycle','diagnostic-stage'}),
    '6':('corpus-transaction',{'wire-fields','theme-freeze'}),
}[batch]
root = repo/f'artifacts/auto-harness-boundary/batch-{batch}'

def load(path):
    return json.loads(path.read_bytes())

def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest().upper()

plan = load(root/'plan.json')
assert digest(root/'runner.dll') == plan['Runner']
assert digest(root/'catalog.json') == plan['Catalog']
assert plan['Catalog'] == digest(Path(__file__).resolve().parent.parent/folder/'catalog.json')
arms = {plan[k]['ContentHash']: k for k in ('original','candidate')}
tasks = {t['Id'] for t in plan['plan']['DevelopmentTasks']}
assert tasks == expected
gates = plan['plan']['Gates']
assert (gates['MinimumDevelopmentQualityGain'],gates['MaximumDurationRatio'],gates['MaximumTokenRatio']) == (.05,1.5,1.25)
assert (plan['Seconds'],plan['Requests'],plan['Builds'],plan['Public'],plan['Main'],plan['Submit'])==(420,12,2,2,8192,256)
assert plan['Model']=='mimo-v2.6-flash'
assert len({t['IndependenceGroup'] for t in load(root/'catalog.json')['Tasks']}) == 6
results = {arm:{} for arm in arms.values()}
read_first = {}
journal = load(next(root.glob('bundles/runs/*/*.json')))
assert journal['stage']=='finished'
for trial in sorted((root/'trials').iterdir()):
    request = load(trial/'request.json')
    arm = arms[request['Version']['ContentHash']]
    task = request['TaskId']
    assert task not in results[arm]
    assert request['RunId']==journal['id'] and request['TrialId']==trial.name
    host = load(trial/'host-result.json')['Result']
    handoff = load(trial/'submission.json')
    if host['Completed']:
        assert handoff['SubmissionDecision']['Accepted']
        assert handoff['SourceHash']==digest(trial/'handoff/source.cs')==handoff['SubmissionDecision']['SourceHash']
    else:
        assert not handoff['SubmissionDecision'] and not host['Passed']
    assert handoff['ElapsedSeconds']<=420
    transports = sorted((trial/'repair').rglob('transport-*.json'))
    assert 1<=len(transports)<=12
    if batch in ('6','7') and arm=='candidate':
        for f in (trial/'repair').glob('request-*.json'):
            req=load(f)
            assert [t['Id'] for t in req['Tools']]==(['submit_source'] if req['MaxOutputTokens']==256 else ['apply_edits'])
    if batch=='8' and arm=='candidate':
        actions=[]
        for path in transports:
            req=load(path.with_name(path.name.replace("transport-","request-")))
            [action]=[t['Id'] for t in req['Tools']]
            assert action in ('read_file','apply_edits','submit_source')
            assert req['MaxOutputTokens']==(256 if action=='submit_source' else 8192)
            assert load(path)['ProseStops']==(None if action=='submit_source' else ['Let me ','```'])
            if not actions or actions[-1]!=action: actions.append(action)
        assert actions[0]=='read_file'
        events=[json.loads(line) for line in (trial/'repair/events.jsonl').read_text().splitlines()]
        calls=[e['ToolId'] for e in events if 'ToolId' in e]
        if host['Completed']:
            assert calls[0]=='read_file' and calls[-1]=='submit_source' and 'apply_edits' in calls
        reasons=[load(p)['StopReason'] for p in transports]
        read_first[task]=dict(calls=calls,stopReasons=reasons,firstToolMs=load(transports[0])['FirstToolMs'],
            finalProbeFailures=None)
        if host['Completed']: assert actions==['read_file','apply_edits','submit_source']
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
    assert len(probes)<=2
    if arm=='original': assert not probes
    if arm=='candidate' and host['Completed']: assert probes
    if probes and host['Completed']:
        assert any(p['hash']==handoff['SourceHash'] for p in probes)
        assert all(p['split']==('public' if task in plan['Reserved'] else 'probe') for p in probes)
        snapshots = {p['hash']:{c['Name']:c['Passed'] for c in p['checks']} for p in probes}
        assert len(list(trial.glob('guard/*'))) == len(probes)
        for p in (trial/'guard').iterdir():
            target = next(t['TargetBefore']['Path'] for t in load(root/'catalog.json')['Tasks'] if t['Id']==task)
            assert digest(p/Path(target).name) in snapshots
        events = [json.loads(line) for line in (trial/'repair/events.jsonl').read_text().splitlines()]
        kept = {}
        for event in events:
            tool = event.get('Result',{})
            if tool.get('ToolId') not in ('apply_edits','replace_lines','replace_text'): continue
            response = (tool.get('Result') or {}).get('Content')
            if isinstance(response,dict) and response.get('written'):
                nxt = snapshots[response['sourceHash']]
                assert all(n in nxt and (not v or nxt[n]) for n,v in kept.items())
                kept = nxt
        assert kept == snapshots[handoff['SourceHash']]
        if batch=='8':
            read_first[task]['finalProbeFailures']=[name for name,passed in kept.items() if not passed]
    results[arm][task]=dict(complete=host['Completed'],passed=host['Passed'],seconds=metrics['ElapsedSeconds'],tokens=count,
        requests=len(transports),checks={c['Name']:c['Passed'] for c in host['Checks']})
final=load(root/'result.json')
assert set(results['original'])==set(results['candidate'])
assert final['tokens']==sum(v['tokens'] for group in results.values() for v in group.values())<=3000000
assert load(root/'usage.json')==dict(Known=final['tokens'],Unknown=False)
def pair(ids,gain):
    def total(key,arm):
        return sum(results[arm][task][key] for task in ids)
    ratios={k:total(k,'candidate')/total(k,'original') for k in ['tokens','seconds']}
    regressions=[(t,k) for t in ids for k,v in results['original'][t]['checks'].items() if v and not results['candidate'][t]['checks'].get(k)]
    complete=all(group[t]['complete'] for group in results.values() for t in ids)
    delta=(total('passed','candidate')-total('passed','original'))/len(ids) if complete else None
    return dict(ratios=ratios,regressions=regressions,gain=delta,
        passed=complete and not regressions and ratios['seconds']<=1.5 and ratios['tokens']<=1.25 and delta>=gain)
groups={'development':pair(tasks,.05)}
if groups['development']['passed']:
    validation={t['Id'] for t in plan['plan']['ValidationTasks']}
    groups['validation']=pair(validation,0)
    tasks |= validation
    if groups['validation']['passed']:
        tasks |= set(plan['Reserved'])
        groups['reserved']=pair(plan['Reserved'],0)
        assert groups['reserved']['passed']==load(root/'reserved-result.json')['Passed']
assert set(results['original'])==tasks
if groups.get('reserved',{}).get('passed'):
    assert final['outcome']=='Promoted' and final['Active']['Revision']==2 and final['Active']['Version']==plan['candidate']
    assert digest(root/'boundary.zip')==load(root/'receipt.json')['Hash']
else:
    assert final['Active']['Revision']==1 and final['Active']['Version']==plan['original']
    assert not any((root/f).exists() for f in ['receipt.json','delivery','boundary.zip'])
print(json.dumps(dict(results=results,groups=groups,outcome=final['outcome'],**({"readFirst":read_first} if read_first else {})),indent=2))
