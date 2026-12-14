"""Read-only audit of the first fixed SDK/history run. No provider calls or retries.

Checks persisted SDK decisions against real session, task, submission, transport and
snapshot artifacts. This receipt intentionally expects an incomplete baseline;
it must not be reused as an acceptance rule for a different experiment.
"""
import argparse
import copy
import hashlib
import json
from pathlib import Path


def read(path):
    return json.loads(path.read_text())


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest().upper()


def decision_gate(result, journal):
    assert result['Result']['Outcome'] == 3  # IncompleteEvaluation
    assert result['Result']['Rounds'] == 0 and result['Result']['Candidate'] is None
    assert result['Active']['Version'] == result['Result']['Original']
    assert result['Active']['Revision'] == 1 and result['Result']['ActivatedRevision'] is None
    assert result['OriginalSessionPinned'] and not result['GenerationUsage']
    trials = journal['trials']
    assert len(trials) == journal['executions'] == result['Result']['TaskExecutions'] == 8
    assert sum(not t['result']['completed'] for t in trials) == 1
    assert not any(t['result']['passed'] and not t['result']['completed'] for t in trials)
    assert not journal['rounds'] and journal['stage'] == 'finished'
    assert journal['result']['outcome'] == 3
    assert {t['taskId'] for t in trials} == {'manifest-snapshot', 'workspace-gates', 'resource-base', 'terminal-margin'}
    assert not any(t['taskId'] in {'plan-readonly', 'stream-sentinels'} for t in trials)


def audit(directory, self_check=False):
    result = read(directory / 'result.json')
    plan = read(directory / 'plan.json')
    store = Path(result['IsolatedStore'])
    journal = read(store / 'runs' / result['Result']['RunId'] / 'journal.json')
    decision_gate(result, journal)
    assert plan['Plan']['EvaluationSetId'] == 'expanded-history-04EF7082-sdk-acceptance-v1'
    assert plan['Plan']['MaximumRounds'] == plan['Plan']['Repeats'] == 1
    assert plan['Plan']['MaximumTaskExecutions'] == 16
    assert sha(directory / 'source-snapshot/catalog.json') == plan['CatalogSha256']
    controls = read(directory / 'controls.json')
    tools = read(directory / 'tool-controls.json')
    assert controls['Passed'] and len(controls['Controls']) == 24
    assert all(c['Passed'] for c in controls['Controls']) and all(c['Passed'] for c in tools)
    assert len(list((directory / 'generator').glob('request-*.json'))) == 0
    # The stable dataset identity must remain unclaimed, and the actual pointer unchanged.
    claim_name = hashlib.sha256(('repository-repair\n' + plan['Plan']['EvaluationSetId']).encode()).hexdigest().upper() + '.json'
    assert not (store / 'evaluations' / claim_name).exists()
    assert read(store / 'active/repository-repair.json')['activation'] == journal['originalActivation']
    rows, totals, schemas, all_transports = [], {}, {}, []
    for trial in journal['trials']:
        td = directory / 'trials' / trial['trialId']
        request = read(td / 'request.json')
        profile = read(td / 'model-profile.json')
        scored = read(td / 'sdk-result.json')
        report = read(td / 'report.json')
        submission = read(td / 'submission.json')
        assert request['TaskId'] == trial['taskId'] and request['TrialId'] == trial['trialId']
        assert profile['Model'] == 'mimo-v2.6-flash' and profile['ThinkingMode'] == 'disabled'
        assert (profile['Seconds'], profile['Rounds'], profile['ModelCalls'], profile['PublicVerifications']) == (180, 12, 12, 2)
        assert profile['CompilationPolicy'] == 'syntax-only.v1' and profile['DiagnosticContextPolicy'] == 'none'
        bare = request['BareModel']
        assert bare == (trial['version'] is None) == profile['BareModel']
        assert scored['Completed'] == trial['result']['completed'] and scored['Passed'] == trial['result']['passed']
        assert scored['Completed'] == (report['Status'] in {'passed', 'task-failed'})
        requests = [read(p) for p in sorted((td / 'repair').glob('request-*.json'))]
        assert len(requests) <= 12
        assert all(r['MaxOutputTokens'] == 8192 for r in requests)
        for req in requests:
            names = [t['Id'] for t in req['Tools']]
            assert ('skill' not in names) if bare else ('skill' in names)
        if bare:
            assert not report['SkillLoaded']
            assert 'Load the applicable skill' not in requests[0]['Messages'][0]['Text']
        else:
            assert report['SkillLoaded'] and profile['SkillHash'] == request['Version']['ContentHash']
            blob = td / 'skill-store/versions/repository-repair' / profile['SkillHash'] / 'SKILL.md'
            assert sha(blob) == profile['SkillHash']
            events = [json.loads(line) for line in (td / 'repair/events.jsonl').read_text().splitlines()]
            loaded = [e['Result']['Result']['Content'] for e in events if e.get('Result', {}).get('ToolId') == 'skill' and e['Result'].get('Result')]
            assert any(e.get('versionHash') == profile['SkillHash'] and e.get('ok') for e in loaded)
        key = trial['taskId']
        schema = [t for t in requests[0]['Tools'] if t['Id'] != 'skill']
        if key in schemas:
            assert schemas[key] == schema
        schemas[key] = schema
        transports = [read(p) for p in sorted((td / 'repair').glob('transport-*.json'))]
        assert len(transports) == len(requests)
        assert all(t['SentThinkingType'] == 'disabled' and t['FirstThinkingMs'] is None for t in transports)
        all_transports.extend(transports)
        if scored['Completed']:
            assert submission['Outcome'] == 'Submitted' and submission['SubmissionDecision']['Accepted']
            target = directory / 'source-snapshot/catalog.json'
            catalog_task = next(t for t in read(target)['Tasks'] if t['Id'] == key)
            filename = Path(catalog_task['TargetBefore']['Path']).name
            assert sha(td / 'sealed-submission' / filename) == submission['SourceHash'] == report['SourceHash']
            assert scored['Passed'] == all(c['Passed'] for c in report['Checks'])
        group = 'bare' if bare else 'original'
        count = totals.setdefault(group, {'Attempts': 0, 'Completed': 0, 'Passed': 0})
        count['Attempts'] += 1
        count['Completed'] += int(scored['Completed'])
        count['Passed'] += int(scored['Completed'] and scored['Passed'])
        rows.append({'Task': key, 'Arm': group, 'Completed': scored['Completed'], 'Passed': scored['Passed'],
                     'ChecksPassed': sum(c['Passed'] for c in report['Checks']), 'ChecksTotal': len(report['Checks']),
                     'FailedChecks': [c['Name'] for c in report['Checks'] if not c['Passed']],
                     'Seconds': submission['ElapsedSeconds'], 'Requests': len(requests),
                     'ObservedTransportSeconds': round(sum(t['ElapsedMs'] for t in transports) / 1000, 3),
                     'LongestTransportSeconds': round(max(t['ElapsedMs'] for t in transports) / 1000, 3),
                     'Evidence': str(td / 'report.json')})
    assert totals['original'] == {'Attempts': 4, 'Completed': 4, 'Passed': 3}
    assert totals['bare'] == {'Attempts': 4, 'Completed': 3, 'Passed': 1}
    if self_check:
        for mutate in [lambda r, j: r['Active'].update(Revision=2),
                       lambda r, j: r['Result'].update(Candidate=r['Result']['Original']),
                       lambda r, j: next(t for t in j['trials'] if not t['result']['completed'])['result'].update(completed=True),
                       lambda r, j: r['Result'].update(Outcome=0)]:
            r, j = copy.deepcopy(result), copy.deepcopy(journal)
            mutate(r, j)
            try:
                decision_gate(r, j)
            except AssertionError:
                pass
            else:
                raise AssertionError('Tampered decision was accepted')
    return {'Audit': 'PASS', 'Outcome': 'IncompleteEvaluation', 'Controls': '24/24',
            'ToolChecks': f'{len(tools)}/{len(tools)}', 'Groups': totals, 'Trials': sorted(rows, key=lambda r: (r['Arm'], r['Task'])),
            'ModelRequests': len(all_transports), 'GeneratorRequests': 0, 'ValidationRequests': 0,
            'HoldoutClaimed': False, 'Promoted': False, 'OldSessionPinned': True,
            'SelfCheckTamperCases': 4 if self_check else 0,
            'Conclusion': 'Bare resource-base execution timed out unsubmitted. Do not score it as failure or generate/promote from an incomplete baseline. No candidate effect was measured.'}


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('directory', type=Path)
    parser.add_argument('--self-check', action='store_true')
    args = parser.parse_args()
    result = audit(args.directory, args.self_check)
    out = args.directory / 'sdk-audit.json'
    out.write_text(json.dumps(result, indent=2, ensure_ascii=False) + '\n')
    print(json.dumps(result, indent=2, ensure_ascii=False))
