"""Audit a frozen development-only paired experiment. Reject mismatches before comparison."""
import argparse
import hashlib
import json
from pathlib import Path


def read(path):
    return json.loads(path.read_text())


def sha(data):
    if isinstance(data, str):
        data = data.encode()
    return hashlib.sha256(data).hexdigest().upper()


def canonical(value):
    return json.dumps(value, sort_keys=True, ensure_ascii=False)


def analyze(directory, split="development"):
    manifest = read(directory / 'manifest.json')
    report = read(directory / 'report.json')
    assert split in ('development', 'validation')
    assert report['Schema'] == 'corpus-' + split + '-paired.v1'
    assert manifest['Split'] == report['Split'] == split
    assert report['Complete'] and report['Repeats'] == manifest['Repeats'] == 2
    assert read(directory / 'controls.json')['Passed']
    assert all(c['Passed'] for c in read(directory / 'tool-checks.json'))
    tasks = {t['Id']: t for t in manifest['Tasks']}
    expected_tasks = {'development': {'shell-home', 'job-retention'}, 'validation': {'preset-unknown', 'overflow-specificity'}}
    assert set(tasks) == expected_tasks[split]
    assert all(t['Split'] == split for t in tasks.values())
    if split == 'validation':
        plan = read(directory / 'validation-plan.json')
        assert plan['CandidateHash'] == manifest['CandidateHash'] == 'F845D1963DDC04F0C361A713E6F6D153969A23019E2F6FC4AE6C20F97A0E2462'
        assert plan['Split'] == split and plan['Repeats'] == 2 and plan['ExpectedTrials'] == 8
        assert set(plan['Tasks']) == set(tasks)
    skills = {a: (directory / (a + '.SKILL.md')).read_text() for a in ['baseline', 'candidate']}
    assert sha(skills['baseline']) == manifest['SkillHash']
    assert sha(skills['candidate']) == manifest['CandidateHash']
    candidate = read(Path(manifest['CandidateManifest']))
    assert candidate['SkillHash'] == manifest['CandidateHash']
    assert candidate['ParentSkillHash'] == manifest['SkillHash']
    assert sha(Path(candidate['SkillFile']).read_text()) == candidate['SkillHash']
    assert sha((Path(manifest['CandidateManifest']).parent / 'evidence.json').read_text()) == candidate['EvidenceHash']
    snapshot = directory / 'runner-snapshot'
    for field, name in [('RunnerHash', 'Dougong.Evolution.Experiment.dll'), ('AgentHash', 'Dougong.Agent.dll'),
                        ('AiHash', 'Dougong.Ai.dll'), ('SyntaxParserHash', 'Microsoft.CodeAnalysis.CSharp.dll'),
                        ('SyntaxCoreHash', 'Microsoft.CodeAnalysis.dll')]:
        assert sha((snapshot / name).read_bytes()) == manifest[field], field
    expected_order = [(task, repeat, arm) for task in tasks for repeat in [1, 2]
                      for arm in (['baseline', 'candidate'] if repeat == 1 else ['candidate', 'baseline'])]
    rows = report['Trials']
    assert report['ExpectedTrials'] == len(rows) == len(expected_order) == 8
    assert [(r['Task'], r['Repeat'], r['Arm']) for r in rows] == expected_order
    profile = None
    initial = {}
    requests = 0
    for row in rows:
        path = Path(row['Directory'])
        p = read(path / 'model-profile.json')
        assert p.pop('SkillHash') == sha(skills[row['Arm']])
        if profile is None:
            profile = p
        assert p == profile, 'model profile mismatch'
        assert p['Model'] == 'mimo-v2.6-flash' and p['ThinkingMode'] == 'disabled'
        assert p['Rounds'] == p['ModelCalls'] == 12 and p['Seconds'] == 180
        for field in ['SystemHash', 'WorkflowVersion', 'WorkflowPolicyHash', 'SubmissionPolicy', 'SyntaxPolicy', 'WireArgumentPolicy', 'EditPolicy', 'PublicVerifications']:
            assert p[field] == manifest[field], field
        tm = read(path / 'task-manifest.json')
        assert tm['Task'] == tasks[row['Task']] and tm['Repeat'] == row['Repeat']
        assert tm['Arm'] == row['Arm'] and tm['SkillHash'] == sha(skills[row['Arm']])
        assert (path / 'repair/skills/repository-repair/SKILL.md').read_text() == skills[row['Arm']]
        first = read(path / 'repair/request-01.json')
        assert sha(first['Messages'][0]['Text']) == manifest['SystemHash']
        assert sha(first['Messages'][1]['Text']) == tm['ContractHash']
        assert tasks[row['Task']]['TargetBefore']['Sha256'] in first['Messages'][-1]['Text']
        start = canonical(first)
        assert initial.setdefault(row['Task'], start) == start, 'initial messages/tool schema differ'
        result = read(path / 'report.json')
        submission = read(path / 'submission.json')
        assert result['Status'] == row['Status'] and submission['Outcome'] == row['Outcome']
        assert result['SkillLoaded'] and submission['SkillLoaded']
        events = [json.loads(l) for l in (path / 'repair/events.jsonl').read_text().splitlines()]
        loads = [e['Result']['Result']['Content'] for e in events if e.get('Result', {}).get('ToolId') == 'skill'
                 and e['Result'].get('Outcome') == 0]
        skill = skills[row['Arm']]
        body = skill[skill.index('\n---', 3) + 4:].rstrip()
        description = next(l.removeprefix('description: ') for l in skill.splitlines() if l.startswith('description: '))
        rendered = '<skill_content name="repository-repair">\n' + description + '\n\n' + body + '\n</skill_content>'
        assert any(rendered == c.get('content') for c in loads), 'actual loaded skill differs'
        reqs = sorted((path / 'repair').glob('request-*.json'))
        traces = sorted((path / 'repair').glob('transport-*.json'))
        assert 1 <= len(reqs) <= 12 and len(reqs) == len(traces) == len(submission['Usage'])
        requests += len(reqs)
        for trace_path in traces:
            trace = read(trace_path)
            assert trace['HttpStatus'] == 200 and trace['SentThinkingType'] == 'disabled'
            assert trace['HasTerminalSignal'] and trace['RequestedMaxTokens'] == 8192 and trace['ErrorType'] is None
            assert trace['FirstThinkingMs'] is None
        scored = row['Status'] in ('passed', 'task-failed')
        row['Scored'] = scored
        row['Requests'] = len(reqs)
        row['Seconds'] = submission['ElapsedSeconds']
        row['Failures'] = sorted({c['Name'] for c in result['Checks'] if not c['Passed']}) if scored else []
        assert row['Passed'] == sum(c['Passed'] for c in result['Checks']) and row['Total'] == len(result['Checks'])
        if scored:
            assert submission['Outcome'] == 'Submitted' and result['SubmissionDecision']['Accepted']
            receipt = read(path / 'handoff/receipt.json')
            source = (path / 'handoff/source.cs').read_text()
            assert sha(source) == receipt['SourceHash'] == submission['SourceHash'] == result['SourceHash']
            target = Path(tasks[row['Task']]['TargetBefore']['Path']).name
            assert (path / 'sealed-submission' / target).read_text() == source
            journal = [json.loads(l) for l in (path / 'repair/session.jsonl').read_text().splitlines() if l and not l.startswith('#')]
            responses = [e for e in journal if e['Kind'] == 'ModelResponse']
            final = responses[-1]['Payload']['calls']
            assert len(final) == 1 and final[0]['tool'] == 'submit_source'
            assert final[0]['id'] == receipt['InvocationId']
            assert final[0]['arguments']['source_hash'] == receipt['SourceHash']
            timeline = [json.loads(l) for l in (path / 'repair/timeline.jsonl').read_text().splitlines()]
            assert all(e['At'] <= receipt['CreatedAt'] for e in timeline if e['Stage'] == 'model-start')
        else:
            assert not result['Checks'] and not (path / 'sealed-submission').exists()
    pairs = []
    for task in tasks:
        for repeat in [1, 2]:
            a, b = [next(r for r in rows if (r['Task'], r['Repeat'], r['Arm']) == (task, repeat, arm)) for arm in ['baseline', 'candidate']]
            eligible = a['Scored'] and b['Scored']
            pairs.append({'Task': task, 'Repeat': repeat, 'Eligible': eligible, 'Baseline': a['Status'], 'Candidate': b['Status'],
                          'Improved': eligible and a['Status'] == 'task-failed' and b['Status'] == 'passed',
                          'Regressed': eligible and a['Status'] == 'passed' and b['Status'] == 'task-failed'})
    arms = []
    for arm in ['baseline', 'candidate']:
        selected = [r for r in rows if r['Arm'] == arm]
        arms.append({'Arm': arm, 'Attempted': len(selected), 'Scored': sum(r['Scored'] for r in selected),
                     'Passed': sum(r['Status'] == 'passed' for r in selected), 'Failed': sum(r['Status'] == 'task-failed' for r in selected),
                     'Unscored': sum(not r['Scored'] for r in selected), 'Requests': sum(r['Requests'] for r in selected),
                     'Seconds': sum(r['Seconds'] for r in selected)})
    return {'Schema': 'corpus-pair-analysis.v1', 'Split': split, 'ConfigurationMatches': True, 'InitialRequestsMatch': True,
            'ActualSkillLoadsMatch': True, 'ReceiptsMatch': True, 'Requests': requests, 'ModelProfile': profile,
            'Arms': arms, 'Pairs': pairs, 'Trials': rows,
            'EligiblePairs': sum(p['Eligible'] for p in pairs), 'Improvements': sum(p['Improved'] for p in pairs),
            'Regressions': sum(p['Regressed'] for p in pairs),
            'Conclusion': 'Fixed ' + split + ' comparison; unscored attempts are separate. No statistical, generalization or activation claim.'}


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directory', type=Path)
    parser.add_argument('--split', choices=['development', 'validation'], default='development')
    args = parser.parse_args()
    result = analyze(args.directory, args.split)
    (args.directory / 'paired-analysis.json').write_text(json.dumps(result, ensure_ascii=False, indent=2) + '\n')
    print(json.dumps({k: result[k] for k in ['Arms', 'EligiblePairs', 'Improvements', 'Regressions', 'Requests']}, indent=2))
