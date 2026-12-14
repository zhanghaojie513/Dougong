"""Describe observed tool workflows in an already frozen paired development batch.
No provider calls, reference fixes, reserved tasks, or candidate generation.
"""
import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import re


def read(path):
    return json.loads(path.read_text())


def analyze(directory, split="development"):
    paired = read(directory / 'paired-analysis.json')
    report = read(directory / 'report.json')
    assert report['Complete'] and paired['ConfigurationMatches']
    assert report['Split'] == split and split in ['development', 'validation']
    assert len(report['Trials']) == 8
    expected_tasks = {'development': {'shell-home', 'job-retention'}, 'validation': {'preset-unknown', 'overflow-specificity'}}
    assert {t['Task'] for t in report['Trials']} == expected_tasks[split]
    inputs = {'report.json': hashlib.sha256((directory / 'report.json').read_bytes()).hexdigest().upper()}
    manifest = read(directory / 'manifest.json')
    original_hashes = {t['Id']: t['TargetBefore']['Sha256'] for t in manifest['Tasks']}
    rows = []
    edits = {'apply_edits', 'replace_lines', 'replace_text'}
    for trial in report['Trials']:
        path = Path(trial['Directory'])
        inputs[str((path / 'repair/session.jsonl').relative_to(directory.resolve()))] = hashlib.sha256((path / 'repair/session.jsonl').read_bytes()).hexdigest().upper()
        records = [json.loads(l) for l in (path / 'repair/session.jsonl').read_text().splitlines() if l and not l.startswith('#')]
        round_number = 0
        calls = {}
        rounds = []
        tools = Counter()
        rejected = []
        verification = []
        first_edit = first_write = None
        source_reads = []
        for record in records:
            payload = record['Payload']
            if isinstance(payload, str):
                try:
                    payload = json.loads(payload)
                except json.JSONDecodeError:
                    continue
            if record['Kind'] == 'ModelResponse':
                round_number += 1
                rounds.append({'Round': round_number, 'Tools': [c['tool'] for c in payload['calls']]})
                for call in payload['calls']:
                    assert call['id'] not in calls
                    calls[call['id']] = (round_number, call)
                    tools[call['tool']] += 1
                    if call['tool'] in edits and first_edit is None:
                        first_edit = round_number
            if record['Kind'] != 'ToolCallCompleted':
                continue
            rnd, call = calls[payload['id']]
            tool = call['tool']
            content = json.loads(payload['content']) if payload.get('content') else {}
            error = content.get('error')
            if payload['outcome'] != 'Succeeded' or error:
                rejected.append({'Round': rnd, 'Tool': tool, 'Outcome': payload['outcome'], 'Error': error,
                                 'Diagnostic': payload.get('diagnostic')})
            if tool in edits and content.get('written', content.get('replaced', False)) and first_write is None:
                first_write = rnd
            if tool == 'read_file' and call['arguments'].get('path', '').endswith('.cs'):
                lines = content.get('content', '').splitlines()
                source_reads.append({'Round': rnd, 'Path': call['arguments']['path'],
                                     'StartLine': content.get('startLine'), 'ReturnedLines': len(lines), 'SourceHash': content.get('sourceHash')})
            if tool == 'verify_examples':
                checks = content.get('Checks', [])
                verification.append({'Round': rnd, 'SourceHash': content.get('SourceHash'), 'StartingSource': content.get('SourceHash') == original_hashes[trial['Task']], 'Checks': len(checks),
                                     'Passed': sum(c['Passed'] for c in checks),
                                     'FailedNames': [c['Name'] for c in checks if not c['Passed']],
                                     'CompilerCodes': sorted({code for c in checks for code in re.findall(r'error (CS\d+):', c.get('Actual', ''))})})
        submission = read(path / 'submission.json')
        requests = sorted((path / 'repair').glob('request-*.json'))
        assert len(requests) == round_number == len(submission['Usage'])
        result = read(path / 'report.json')
        final_source = (path / 'handoff/source.cs').read_bytes()
        assert hashlib.sha256(final_source).hexdigest().upper() == result['SourceHash']
        pre_edit_reads = [r for r in source_reads if first_edit is not None and r['Round'] < first_edit]
        unique_lines = {(r['Path'], r['SourceHash'], n) for r in pre_edit_reads for n in range(r['StartLine'], r['StartLine'] + r['ReturnedLines'])}
        rows.append({'Task': trial['Task'], 'Repeat': trial['Repeat'], 'Arm': trial['Arm'], 'Status': trial['Status'],
                     'Requests': round_number, 'Seconds': submission['ElapsedSeconds'], 'Tools': dict(tools),
                     'FirstEditRound': first_edit, 'FirstWriteRound': first_write,
                     'SourceReadsBeforeFirstEdit': len(pre_edit_reads), 'ReturnedSourceLinesBeforeFirstEdit': sum(r['ReturnedLines'] for r in pre_edit_reads),
                     'DistinctSourceLinesBeforeFirstEdit': len(unique_lines),
                     'RejectedEdits': rejected, 'Verifications': verification,
                     'FinalHashVerified': bool(verification) and verification[-1]['SourceHash'] == result['SourceHash'],
                     'FinalHashPublicPassed': result['PublicPassForFinalSource'], 'SourceReads': source_reads, 'Rounds': rounds})
    arms = []
    for arm in ['baseline', 'candidate']:
        selected = [r for r in rows if r['Arm'] == arm]
        counts = Counter()
        for row in selected:
            counts.update(row['Tools'])
        arms.append({'Arm': arm, 'ToolCalls': dict(counts), 'ExplicitBuildCalls': counts['build'],
                     'ReadCalls': counts['read_file'], 'SearchCalls': counts['search_source'],
                     'EditAttempts': sum(counts[t] for t in edits), 'RejectedCalls': sum(len(r['RejectedEdits']) for r in selected),
                     'VerificationCalls': counts['verify_examples'],
                     'StartingSourceVerifications': sum(v['StartingSource'] for r in selected for v in r['Verifications']),
                     'BuildFailedVerifications': sum('build' in v['FailedNames'] for r in selected for v in r['Verifications']),
                     'FinalHashVerifiedTrials': sum(r['FinalHashVerified'] for r in selected),
                     'FinalHashPublicPassedTrials': sum(r['FinalHashPublicPassed'] for r in selected)})
    return {'Schema': 'corpus-workflow-analysis.v1', 'Batch': str(directory.resolve()), 'InputHashes': inputs, 'AnalyzerHash': hashlib.sha256(Path(__file__).read_bytes()).hexdigest().upper(), 'Trials': rows, 'Arms': arms,
            'Conclusion': 'Observed traces only; cannot identify a causal Skill defect, separate length from content, or infer hidden reasoning.'}


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directory', type=Path)
    parser.add_argument('--split', choices=['development', 'validation'], default='development')
    args = parser.parse_args()
    result = analyze(args.directory, args.split)
    (args.directory / 'workflow-analysis.json').write_text(json.dumps(result, ensure_ascii=False, indent=2) + '\n')
    for row in result['Trials']:
        print(row['Task'], row['Repeat'], row['Arm'], 'first edit', row['FirstEditRound'],
              'read lines', row['ReturnedSourceLinesBeforeFirstEdit'], 'distinct', row['DistinctSourceLinesBeforeFirstEdit'],
              'verify', [(v['Round'], v['Passed'], v['Checks'], v['CompilerCodes']) for v in row['Verifications']],
              'rejections', [(r['Round'], r['Tool'], r['Error'] or r['Outcome']) for r in row['RejectedEdits']],
              'final verified', row['FinalHashVerified'])
    print(json.dumps(result['Arms'], indent=2))
