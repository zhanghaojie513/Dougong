"""Audit the separately frozen v2 batch against actual model and host artifacts.
No model calls. Refuses scoring an unfinished or unsubmitted attempt as a pass.
"""
import argparse
import hashlib
import json
from pathlib import Path

OUTCOMES = ['Promoted', 'ValidatedCandidate', 'NoImprovement', 'IncompleteEvaluation',
            'ValidationRejected', 'EvaluationSetAlreadyUsed', 'ActivationConflict', 'Cancelled', 'Failed']
DEV = {'manifest-snapshot', 'workspace-gates', 'resource-base', 'terminal-margin'}
RESERVED = {'plan-readonly', 'stream-sentinels'}


def read(path):
    return json.loads(path.read_text())


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest().upper()


def audit(directory):
    result = read(directory / 'result.json')
    plan = read(directory / 'plan.json')
    assert plan['Schema'] == 'sdk-historical-plan.v2'
    assert plan['Plan']['MaximumRounds'] == 3 and plan['Plan']['Repeats'] == 1
    assert plan['Plan']['MaximumTaskExecutions'] == 24 and not plan['Plan']['AllowShorterTie']
    assert plan['PerTask']['Seconds'] == 420 and plan['PerTask']['SubmitAfterSeconds'] == 180
    assert plan['PerTask']['SubmitAtRequest'] == 11 and plan['PerTask']['SubmitOutputTokens'] == 256
    assert sha(directory / 'source-snapshot/catalog.json') == plan['CatalogSha256']
    catalog = read(directory / 'source-snapshot/catalog.json')
    definitions = {t['Id']: t for t in catalog['Tasks']}
    store = Path(result['IsolatedStore'])
    claim = read(store.parent / 'batch-v2.claim.json')
    assert Path(claim['Directory']).resolve() == directory.resolve()
    assert claim['FrozenPlanHash'] == sha(directory / 'plan.json')
    journal = read(store / 'runs' / result['Result']['RunId'] / 'journal.json')
    assert journal['stage'] == 'finished'
    assert journal['executions'] == result['Result']['TaskExecutions'] == len(journal['trials']) <= 24
    assert len(journal['rounds']) == result['Result']['Rounds'] <= 3
    assert result['OriginalSessionPinned']
    assert read(directory / 'controls.json')['Passed']
    tools = read(directory / 'tool-controls.json')
    assert len(tools) == 46 and all(c['Passed'] for c in tools)
    assert all(c['Passed'] for c in read(directory / 'controls.json')['Controls'])
    groups, rows, transports, schemas, phase_requests = {}, [], [], {}, 0
    initial_hash = result['Result']['Original']['ContentHash']
    pointer = read(store / 'active/repository-repair.json')['activation']
    assert pointer['revision'] == result['Active']['Revision']
    assert pointer['version']['contentHash'] == result['Active']['Version']['ContentHash']
    session_key = hashlib.sha256(b'history-before-evolution').hexdigest().upper()
    assert read(store / 'sessions' / session_key / 'repository-repair.json')['binding']['version']['contentHash'] == initial_hash
    candidate_hashes = {r['candidate']['contentHash'] for r in journal['rounds'] if r['candidate']}
    for trial in journal['trials']:
        td = directory / 'trials' / trial['trialId']
        request = read(td / 'request.json')
        profile = read(td / 'model-profile.json')
        host_error = read(td / 'adapter-error.json') if (td / 'adapter-error.json').exists() else None
        if host_error:
            assert not trial['result']['completed'] and not trial['result']['passed']
            assert Path(trial['result']['evidenceId']).resolve() == (td / 'adapter-error.json').resolve()
        sdk = read(td / 'sdk-result.json') if (td / 'sdk-result.json').exists() else {
            'Completed': trial['result']['completed'], 'Passed': trial['result']['passed']}
        report = read(td / 'report.json') if (td / 'report.json').exists() else None
        submission = read(td / 'submission.json')
        tid = trial['taskId']
        assert request['TaskId'] == tid
        if report: assert report['TaskId'] == tid
        bare = request['BareModel']
        version = request['Version']
        assert bare == (version is None) == profile['BareModel']
        h = None if bare else version['ContentHash']
        assert h is None or h == initial_hash or h in candidate_hashes
        assert (profile['Seconds'], profile['SubmitAfterSeconds'], profile['SubmitAtRequest']) == (420, 180, 11)
        assert profile['FinalRequestPolicy'] == 'clock-reserved-submit.v2'
        assert profile['Model'] == 'mimo-v2.6-flash' and profile['ThinkingMode'] == 'disabled'
        assert profile['CompilationPolicy'] == 'syntax-only.v1' and profile['DiagnosticContextPolicy'] == 'none'
        assert profile['ModelCalls'] == profile['Rounds'] == 12 and profile['PublicVerifications'] == 2
        assert sdk['Completed'] == trial['result']['completed']
        assert sdk['Passed'] == trial['result']['passed']
        assert sdk['Completed'] == (report is not None and report['Status'] in {'passed', 'task-failed'})
        assert not sdk['Passed'] or sdk['Completed']
        requests = sorted((td / 'repair').glob('request-*.json'))
        assert len(requests) <= 12
        for i, path in enumerate(requests, 1):
            req = read(path)
            names = [t['Id'] for t in req['Tools']]
            phase = 'SUBMISSION PHASE:' in req['Messages'][-1]['Text']
            assert phase or i < 11
            if phase:
                phase_requests += 1
                assert names == ['submit_source'] and req['MaxOutputTokens'] == 256
            else:
                assert req['MaxOutputTokens'] == 8192
                assert ('skill' not in names) if bare else ('skill' in names)
                common = [t for t in req['Tools'] if t['Id'] != 'skill']
                if tid in schemas:
                    assert schemas[tid] == common
                schemas[tid] = common
        if bare:
            if report: assert not report['SkillLoaded']
            assert 'Load the applicable skill' not in read(requests[0])['Messages'][0]['Text']
        else:
            if report: assert report['SkillLoaded']
            assert profile['SkillHash'] == h
            blob = td / 'skill-store/versions/repository-repair' / h / 'SKILL.md'
            assert sha(blob) == h
            events = [json.loads(line) for line in (td / 'repair/events.jsonl').read_text().splitlines()]
            loads = [e['Result']['Result']['Content'] for e in events if e.get('Result', {}).get('ToolId') == 'skill' and e['Result'].get('Result')]
            assert any(e.get('ok') and e.get('versionHash') == h for e in loads)
        wire = [read(p) for p in sorted((td / 'repair').glob('transport-*.json'))]
        assert len(wire) == len(requests)
        assert all(t['SentThinkingType'] == 'disabled' and t['FirstThinkingMs'] is None for t in wire)
        transports.extend(wire)
        if sdk['Completed']:
            assert submission['Outcome'] == 'Submitted' and submission['SubmissionDecision']['Accepted']
            filename = Path(definitions[tid]['TargetBefore']['Path']).name
            assert sha(td / 'sealed-submission' / filename) == submission['SourceHash'] == report['SourceHash']
            assert sdk['Passed'] == all(c['Passed'] for c in report['Checks'])
            receipt = read(td / 'handoff/receipt.json')
            # No further model start after freezing the submitted snapshot.
            timeline = [json.loads(line) for line in (td / 'repair/timeline.jsonl').read_text().splitlines()]
            assert all(t['At'] <= receipt['CreatedAt'] for t in timeline if t['Stage'] == 'model-start')
        group = ('validation-' if tid in RESERVED else 'development-') + ('bare' if bare else 'original' if h == initial_hash else h)
        total = groups.setdefault(group, {'Attempts': 0, 'Completed': 0, 'Passed': 0})
        total['Attempts'] += 1
        total['Completed'] += int(sdk['Completed'])
        total['Passed'] += int(sdk['Completed'] and sdk['Passed'])
        rows.append({'Task': tid, 'Group': group, 'Completed': sdk['Completed'], 'Passed': sdk['Passed'],
                     'ChecksPassed': sum(c['Passed'] for c in report['Checks']) if report else None, 'ChecksTotal': len(report['Checks']) if report else None,
                     'FailedChecks': [c['Name'] for c in report['Checks'] if not c['Passed']] if report else [],
                     'HostError': host_error, 'SubmissionAccepted': submission['SubmissionDecision'] is not None and submission['SubmissionDecision']['Accepted'],
                     'Requests': len(requests), 'Seconds': submission['ElapsedSeconds'], 'TrialId': trial['trialId']})
    generator_requests = sorted((directory / 'generator').glob('request-*.json'))
    for path in generator_requests:
        req = read(path)
        assert req['MaxOutputTokens'] == 4096 and not req['Tools']
        payload = json.loads(req['Messages'][1]['Text'])
        assert all(f['taskId'] in DEV for f in payload['failures'])
        assert not any(word in path.read_text() for word in RESERVED)
        assert set(payload) == {'currentMarkdown', 'protectedFragments', 'failures'}
    assert len(generator_requests) <= 3
    # Independently replay the SDK's keep gates from per-task whole-task outcomes.
    def outcomes(version, ids):
        return {t['taskId']: t['result'] for t in journal['trials'] if t['taskId'] in ids and
                (None if t['version'] is None else t['version']['contentHash']) == version}
    def complete(batch, ids):
        return set(batch) == ids and all(x['completed'] for x in batch.values())
    def no_regression(a, b):
        return all(not x['passed'] or b[k]['passed'] for k, x in a.items())
    bare = outcomes(None, DEV)
    best = outcomes(initial_hash, DEV)
    best_hash = initial_hash
    cursor = 8
    for rnd in journal['rounds']:
        if rnd['candidate'] is None:
            assert not rnd['kept']
            continue
        candidate_hash = rnd['candidate']['contentHash']
        if rnd['reason'] == 'Unchanged candidate':
            assert not rnd['kept']
            continue
        batch = journal['trials'][cursor:cursor + 4]
        assert len(batch) == 4 and all(t['version']['contentHash'] == candidate_hash for t in batch)
        candidate = {t['taskId']: t['result'] for t in batch}
        cursor += 4
        keep = complete(candidate, DEV) and complete(best, DEV) and complete(bare, DEV) and no_regression(best, candidate) and no_regression(bare, candidate) and sum(x['passed'] for x in candidate.values()) > sum(x['passed'] for x in best.values())
        assert rnd['kept'] == keep
        if keep:
            best, best_hash = candidate, candidate_hash
    outcome = OUTCOMES[result['Result']['Outcome']]
    if outcome == 'Promoted':
        assert best_hash != initial_hash
        ov, cv = outcomes(initial_hash, RESERVED), outcomes(best_hash, RESERVED)
        assert complete(ov, RESERVED) and complete(cv, RESERVED) and no_regression(ov, cv)
        assert result['Active']['Version']['ContentHash'] == best_hash and result['Active']['Revision'] == 2
    else:
        assert result['Active']['Version']['ContentHash'] == initial_hash and result['Active']['Revision'] == 1
        if outcome == 'ValidationRejected':
            ov, cv = outcomes(initial_hash, RESERVED), outcomes(best_hash, RESERVED)
            assert complete(ov, RESERVED) and complete(cv, RESERVED) and not no_regression(ov, cv)
        if outcome == 'NoImprovement':
            assert best_hash == initial_hash and not any(t['taskId'] in RESERVED for t in journal['trials'])
    return {'Audit': 'PASS', 'Outcome': outcome, 'Groups': groups, 'Trials': rows, 'Rounds': journal['rounds'],
            'RepairModelRequests': len(transports), 'GeneratorRequests': len(generator_requests),
            'SubmissionPhaseRequests': phase_requests, 'TaskExecutions': len(rows),
            'OldSessionPinned': result['OriginalSessionPinned'], 'Promoted': outcome == 'Promoted',
            'PreviousBatchPooled': False, 'GeneralizationClaim': False}


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('directory', type=Path)
    args = parser.parse_args()
    summary = audit(args.directory)
    (args.directory / 'sdk-audit-v2.json').write_text(json.dumps(summary, ensure_ascii=False, indent=2) + '\n')
    print(json.dumps(summary, ensure_ascii=False, indent=2))
