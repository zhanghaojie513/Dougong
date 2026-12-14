"""Read-only audit; never invokes a model or reruns a task."""
import hashlib
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
BASE = ROOT / 'artifacts/auto-harness-real/batch-v15'

def read(p): return json.loads(p.read_text())
def sha(p): return hashlib.sha256(p.read_bytes()).hexdigest().upper()
def sha_text(s): return hashlib.sha256(s.encode()).hexdigest().upper()
def lower(v):
    if isinstance(v, dict): return {k.lower(): lower(x) for k, x in v.items()}
    if isinstance(v, list): return [lower(x) for x in v]
    return v

def usage(p):
    files = list(p.rglob('transport-*.json'))
    assert files, str(p)
    tokens = 0
    for f in files:
        d = read(f)
        assert d['HasTerminalSignal'] and d['SentThinkingType'] == 'disabled' and d['HttpStatus'] == 200, str(f)
        u = d['UsageSnapshots'][-1]
        assert 'input_tokens' in u and 'output_tokens' in u
        tokens += sum(u.get(k, 0) for k in ('input_tokens', 'output_tokens', 'cache_read_input_tokens', 'cache_creation_input_tokens'))
    return len(files), tokens

def gate(a, b, gain):
    assert len(a) == len(b)
    preserved = True
    for t in a:
        old = t['result']; new = next(x['result'] for x in b if x['taskid'] == t['taskid'] and x['repeat'] == t['repeat'])
        passed = {c['name'] for c in new['checks'] if c['passed']}
        preserved &= all(c['name'] in passed for c in old['checks'] if c['passed'])
        preserved &= not old['passed'] or new['passed']
        preserved &= new['metrics']['quality'] >= old['metrics']['quality']
    def total(ts, k): return sum(t['result']['metrics']['usage']['tokens'] if k == 'tokens' else t['result']['metrics'][k] for t in ts)
    q = (total(b, 'quality') - total(a, 'quality')) / len(a)
    duration = total(b, 'elapsedseconds') / total(a, 'elapsedseconds')
    tokens = total(b, 'tokens') / total(a, 'tokens')
    complete = all(t['result']['completed'] for t in a + b)
    return dict(Passed=bool(complete and preserved and q + 1e-12 >= gain and duration <= 1.5 and tokens <= 1.25),
                Complete=complete, Preserved=bool(preserved), QualityGain=q, DurationRatio=duration, TokenRatio=tokens,
                OriginalPassed=sum(t['result']['passed'] for t in a), CandidatePassed=sum(t['result']['passed'] for t in b))

claim = read(BASE / 'batch-v15.claim.json'); batch = Path(claim['Directory'])
assert batch.parent == BASE and sha(batch / 'plan.json') == claim['PlanHash']
plan = read(batch / 'plan.json'); result = read(batch / 'result.json')
journal = lower(read(BASE / 'bundles/runs' / result['Result']['RunId'] / 'journal.json'))
assert journal['stage'] == 'finished'
controls = read(batch / 'controls.json')
assert controls['Passed'] and len(controls['Controls']) == 24 and len(controls['Tools']) == 51
assert all(c['Passed'] for c in controls['Controls'] + controls['Tools'])
assert sha(batch / 'runner-source/Dougong.Evolution.Experiment.dll') == plan['RunnerHash']
assert sha(batch / 'runner-source/Dougong.Evolution.dll') == plan['SdkHash']
assert sha(batch / 'runner-source/catalog.json') == plan['CatalogHash']
dev = {t['Id'] for t in plan['Plan']['DevelopmentTasks']}
val = {t['Id'] for t in plan['Plan']['ValidationTasks']}
histories = plan['PriorDevelopmentMemory']
assert len(histories) == 7
for history in histories:
    assert history['CatalogHash'] == plan['CatalogHash']
    assert len(history['OriginalObservations']) == len(history['CandidateObservations']) == 4
    assert all(o['TaskId'] in dev for o in history['OriginalObservations'] + history['CandidateObservations'])
    for obs in history['OriginalObservations'] + history['CandidateObservations']:
        actual = read(Path(obs['EvidenceId']))['Result']
        assert actual['Checks'] == obs['Checks'] and actual['Metrics'] == obs['Metrics']
for memory in batch.glob('memory-*'):
    prior_name = memory.name.removeprefix('memory-')
    prior_base = ROOT / 'artifacts/auto-harness-real' / prior_name
    prior = Path(read(prior_base / (prior_name + '.claim.json'))['Directory'])
    for file, expected in read(memory / 'prior-development-hashes.json').items():
        assert sha(memory / 'prior-development' / file) == expected == sha(prior / file)
original = lower(result['Original']); trials = journal['trials']; versions = {}

def bundle(version):
    h = version['contenthash']
    if h not in versions:
        p = BASE / 'bundles/versions/repository-repair' / h / 'bundle.json'
        assert sha(p) == h
        versions[h] = lower(read(p))
    return versions[h]

def asset(version, kind): return next(a for a in bundle(version)['assets'] if a['kind'] == kind)

all_tokens = all_calls = 0
trial_by_evidence = {}
for t in trials:
    directory = batch / 'trials' / t['id']
    host = lower(read(directory / 'host-result.json'))['result']
    host['feedback'] = host['feedback'][:4096]
    assert host == t['result']
    trial_by_evidence[host['evidenceid']] = t
    count, tokens = usage(directory / 'repair')
    all_tokens += tokens; all_calls += count
    assert tokens == host['metrics']['usage']['tokens'] and count <= 12
    req = read(directory / 'request.json')
    assert req['TaskId'] == t['taskid']
    profile = read(directory / 'model-profile.json')
    assert profile['Model'] == 'mimo-v2.6-flash' and profile['ThinkingMode'] == 'disabled'
    assert profile['Seconds'] == 420 and profile['ModelCalls'] == 12 and profile['PublicVerifications'] == 2
    context = json.loads(asset(t['version'], 2)['content'])
    max_output = lower(context)['maximumoutputtokens']
    assert all(read(f)['RequestedMaxTokens'] <= max_output for f in (directory / 'repair').glob('transport-*.json'))
    params = read(directory / 'execution-parameters.json')['Parameters']
    if params:
        assert asset(t['version'], 3)['target'] == 'tools-structured-scopes-v3'
        assert lower(json.loads(asset(t['version'], 3)['content']))['parameters'] == lower(params)
        assert profile['SubmitAfterSeconds'] == params['SubmitAfterSeconds']
        assert (profile['CompilationPolicy'] == 'precommit-build-shared-two.v1') == params['CompileEdits']
        policy = read(directory / 'tool-execution-policy.json')
        assert policy['EarlyPublicFeedback'] == params['EarlyPublicFeedback']
        assert not policy['SourceValidationRequired'] and policy['ContractAuditRequired'] == params['ContractReview']
        assert policy['AdaptiveReview'] == params['ContractReview']
    submitted = read(directory / 'submission.json')
    if host['completed']:
        assert submitted['SubmissionDecision']['Accepted']
        target = next(t for t in read(batch / 'runner-source/catalog.json')['Tasks'] if t['Id'] == req['TaskId'])['TargetBefore']['Path'].split('/')[-1]
        assert sha(directory / 'sealed-submission' / target) == submitted['SourceHash']
    original_method = asset(original, 1)
    assert original_method in bundle(t['version'])['assets']
    if params:
        methods = [a for a in bundle(t['version'])['assets'] if a['kind'] == 1 and a['target'] == 'learned-method']
        assert len(methods) == (1 if params['MethodDelta'].strip() else 0)
        if methods: assert methods[0]['content'] == params['MethodDelta']
        assert policy['PreloadSource'] == params['PreloadSource'] and policy['TransactionalContractEvidence'] == params['ContractEvidence']
        assert params['PreloadSource'] and params['CompileEdits'] and params['DiagnosticContext']
        if params['PreloadSource']:
            first = read(directory / 'repair/request-01.json')
            user_text = '\n'.join(m.get('Text', '') for m in first['Messages'] if m['Role'] == 'user')
            catalog_task = next(x for x in read(batch / 'runner-source/catalog.json')['Tasks'] if x['Id'] == t['taskid'])
            assert catalog_task['TargetBefore']['Sha256'] in user_text
            assert 'Host starting source snapshot' in user_text and 'Host syntactic declaration ownership map' in user_text
        if params['ContractEvidence'] and host['passed']:
            evidence = submitted['EditContract']
            assert evidence and evidence['SourceHash'] == submitted['SourceHash']
            assert evidence['ContractHash'] == sha_text(next(x for x in read(batch / 'runner-source/catalog.json')['Tasks'] if x['Id'] == t['taskid'])['Contract'])
            source_text = (directory / 'sealed-submission' / target).read_text()
            assert all(c['Quote'] in source_text for c in evidence['Claims'] if c['Quote'])
            assert all(c['Quote'].strip() for c in evidence['Claims'] if c['Status'] == 'covered')

    assert asset(t['version'], 4) == asset(original, 4)

history_inputs = []
for d in sorted((batch / 'optimizer').glob('round-*')):
    r = lower(read(d / 'input.json'))
    assert all(o['taskid'] in dev for o in r['observations'] + r['protectedobservations'])
    assert all(not o['passed'] for o in r['observations'])
    assert all(any(c['passed'] for c in o['checks']) for o in r['protectedobservations'])
    assert len(r['previousattempts']) == int(d.name.split('-')[-1]) - 1
    for attempt in r['previousattempts']:
        for obs in attempt['observations']:
            assert obs['taskid'] in dev
            actual = trial_by_evidence[obs['evidenceid']]
            assert actual['result']['checks'] == obs['checks'] and actual['result']['metrics'] == obs['metrics']
    interface = read(d / 'proposal-interface.json')
    assert interface['Mode'] == 'forced-declarative-function.v1' and not interface['ExecutorRegistered']
    assert interface['Tool'] == 'propose_harness_configuration'
    request_wire = read(d / 'request-01.json')
    assert len(request_wire['Tools']) == 1 and request_wire['Tools'][0]['Name'] == interface['Tool']
    compact = read(d / 'context.json'); mapping = read(d / 'evidence-map.json'); grounding = read(d / 'grounding.json')
    assert grounding['HostOwnedProvenance'] and grounding['ContextHash'] == sha(d / 'context.json')
    assert set(grounding['SourceTaskIds']) == {o['taskid'] for o in r['observations']}
    assert grounding['SourceEvidenceIds'] == [o['evidenceid'] for o in r['observations']]
    assert [mapping[i] for i in compact['currentOptimizationSources']] == grounding['SourceEvidenceIds']
    assert [mapping[i] for i in compact['currentPassedCheckProtections']] == [o['evidenceid'] for o in r['protectedobservations']]
    assert set(compact['tasks']) <= dev and set(compact['evidence']) == set(mapping)
    for identity, fact in compact['evidence'].items():
        host = lower(read(Path(mapping[identity])))['result']
        assert fact['taskId'] in dev and fact['passed'] == host['passed'] and lower(fact['metrics']) == host['metrics']
        assert fact['checks'] == [{'name': c['name'], 'passed': c['passed']} for c in host['checks']]
        excerpt = lower(fact['executionEvidence']) if fact['executionEvidence'] else None
        if excerpt:
            source_dir = Path(mapping[identity]).parent
            submission = read(source_dir / 'submission.json')
            assert excerpt.get('submittedsourcehash', excerpt.get('sourcehash')) == submission['SourceHash']
            catalog_task = next(x for x in read(batch / 'runner-source/catalog.json')['Tasks'] if x['Id'] == fact['taskId'])
            source_file = source_dir / 'sealed-submission' / catalog_task['TargetBefore']['Path'].split('/')[-1]
            assert sha(source_file) == excerpt.get('submittedsourcehash', excerpt.get('sourcehash')) and excerpt.get('startingsourcehash', catalog_task['TargetBefore']['Sha256']) == catalog_task['TargetBefore']['Sha256']
            lines = source_file.read_text().splitlines()
            for change in excerpt.get('submittededitlines', []):
                assert lines[change['line']-1].startswith(change['textexcerpt'])
            assert excerpt['modelclaimsarenotsemanticproof']
            text = source_file.read_text()
            assert all(x['quoteexcerpt'] in text for x in excerpt['selfclaims'] if x['quoteexcerpt'])
    if (d / 'proposal.json').exists():
        choice = lower(read(d / 'normalized-response.json'))
        assert set(choice) == {'parameters','hypothesis'}
        proposal = lower(read(d / 'proposal.json'))
        assert set(proposal['sourcetaskids']) == set(grounding['SourceTaskIds'])
    else:
        assert read(d / 'rejected-response.json')['Rule'] in {'parameter-schema-or-evidence-role','proposal-wire-schema'}
    history_inputs.append(dict(Round=d.name, PreviousAttempts=len(r['previousattempts']), Failures=len(r['observations']), Protected=len(r['protectedobservations'])))
    count, tokens = usage(d); all_tokens += tokens; all_calls += count

baseline = [t for t in trials if t['taskid'] in dev and t['version'] == original]
rounds = []
for r in journal['rounds']:
    if r['version'] is None:
        rounds.append(dict(Round=r['number'], Kept=False, Reason=r['reason'])); continue
    candidates = [t for t in trials if t['taskid'] in dev and t['version'] == r['version']]
    g = gate(baseline, candidates, .05)
    assert g['Passed'] == r['kept']
    rounds.append(dict(Round=r['number'], Kept=r['kept'], Reason=r['reason'], Gate=g,
                       Parameters=lower(json.loads(asset(r['version'], 3)['content']))['parameters']))
    if r['kept']: baseline = candidates

validation = [t for t in trials if t['taskid'] in val]
vg = None
if validation:
    assert any(r.get('Kept') for r in rounds)
    old = [t for t in validation if t['version'] == original]; new = [t for t in validation if t['version'] != original]
    vg = gate(old, new, 0)
    assert read(ROOT / 'artifacts/evolution-sdk/history/reserved-expanded-validation.claim.json')['RunId'] == result['Result']['RunId']
    assert len(validation) == 4
unreturned_generation_tokens = 0
assert result['Result']['KnownTokens'] == result['TotalReportedTokens']
assert all_tokens == result['Result']['KnownTokens'] + unreturned_generation_tokens
if unreturned_generation_tokens: assert result['Result']['Outcome'] == 9
assert result['OldSessionPinned']
if result['Result']['Outcome'] == 0:
    assert vg and vg['Passed'] and result['Active']['Revision'] == 2
else:
    assert result['Active']['Revision'] == 1
out = dict(Batch=str(batch), Outcome=result['Result']['Outcome'], TaskExecutions=len(trials), ActualModelRequests=all_calls,
           TotalReportedTokens=all_tokens, SdkKnownTokens=result['Result']['KnownTokens'], UnreturnedGenerationTokens=unreturned_generation_tokens, BaselinePassed=sum(t['result']['passed'] for t in trials if t['taskid'] in dev and t['version'] == original),
           AdaptiveInputs=history_inputs, Rounds=rounds, Validation=vg, ActiveRevision=result['Active']['Revision'], OldSessionPinned=result['OldSessionPinned'])
print(json.dumps(out, indent=2, ensure_ascii=False))
