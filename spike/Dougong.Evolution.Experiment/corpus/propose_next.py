"""Generate one compact candidate from frozen development feedback. Never activates it."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import urllib.request
from datetime import datetime, timezone
import uuid


def sha(value):
    return hashlib.sha256(value.encode() if isinstance(value, str) else value).hexdigest().upper()


def read(path):
    return json.loads(path.read_text())


def main(previous, batch, output_root):
    candidate = read(previous / 'candidate.json')
    parent = (batch / 'baseline.SKILL.md').read_text()
    former = (previous / 'SKILL.md').read_text()
    assert sha(parent) == candidate['ParentSkillHash']
    assert sha(former) == candidate['SkillHash']
    old_packet_text = (previous / 'evidence.json').read_text()
    assert sha(old_packet_text) == candidate['EvidenceHash']
    old_packet = json.loads(old_packet_text)
    report = read(batch / 'report.json')
    workflow = read(batch / 'workflow-analysis.json')
    assert report['Complete'] and report['Split'] == 'development'
    assert sha((batch / 'report.json').read_bytes()) == workflow['InputHashes']['report.json']
    for relative, digest in workflow['InputHashes'].items():
        assert sha((batch / relative).read_bytes()) == digest
    assert {t['Task'] for t in report['Trials']} == {'shell-home', 'job-retention'}
    assert len(report['Trials']) == len(workflow['Trials']) == 8
    observations = []
    for trial in workflow['Trials']:
        result = next(t for t in report['Trials'] if all(t[k] == trial[k] for k in ['Task', 'Repeat', 'Arm']))
        path = Path(result['Directory'])
        detail = read(path / 'report.json')
        observations.append({k: trial[k] for k in ['Task', 'Repeat', 'Arm', 'Status', 'Requests', 'Seconds', 'Tools',
            'FirstEditRound', 'ReturnedSourceLinesBeforeFirstEdit', 'DistinctSourceLinesBeforeFirstEdit',
            'RejectedEdits', 'Verifications', 'FinalHashVerified', 'FinalHashPublicPassed']}
            | {'FinalFailures': sorted({c['Name'] for c in detail['Checks'] if not c['Passed']})})
    packet = {'ParentSkill': parent, 'PreviousCandidate': former, 'PreviousCandidateHash': sha(former),
              'PriorDevelopmentEvidence': old_packet['Evidence'], 'NewDevelopmentEvidence': observations,
              'ToolsAndBudget': old_packet['Tools'],
              'ObservedMechanisms': [
                  'One candidate consumed both public verifications on compiler errors, then edited without a final verification.',
                  'Another candidate edited after a failing public verification and spent the penultimate request reading instead of verifying; it happened to pass host checks.',
                  'Both candidate attempts on the stateful task read the entire starting file yet still left observation/creation/stop paths updating consumption state. Comments and a new marker did not enforce the rule across callers.',
                  'One baseline and one candidate supplied an unsupported source_hash argument to replace_text. No stale-hash or exact-text-match failure was observed.',
                  'No standalone build calls occurred. Extra work included reads, searches and compiler repair. Length/content/time effects are not causally isolated.'],
              'Interpretation': 'Exploratory development feedback only. All attempts are included. Unscored prior attempts remain separate. Previous candidate did not improve paired success; no causal or generalization claim.'}
    packet_text = json.dumps(packet, ensure_ascii=False, indent=2)
    prompt = ('Generate exactly ONE compact reusable SKILL.md using ONLY the supplied development packet. Return the file only. '
              'Keep the ORIGINAL name and description exactly unchanged. At most 1800 UTF-8 bytes total, aim for 4-5 short actionable bullets. '
              'Avoid task/file/test identifiers, concrete patches, examples, new permissions, guarantees, and exhaustive read-all checklists. '
              'Focus on locating side effects and checking affected callers, distinguishing observing state from mutating it, matching declarations and tool schemas, '
              'and reserving requests for public verification of the final hash and explicit submission. verify_examples already builds; at most two calls. '
              'Respect host round reminders and best-attempt submission even if failures remain. Do not prescribe extra verification beyond budget or silently weaken contracts. '
              'This replaces the previous unsuccessful candidate; preserve minimal general repair and resource bounds. Do not claim improvement.\n' + packet_text)
    directory = output_root / (datetime.now(timezone.utc).strftime('%Y%m%d-%H%M%S') + '-corpus-proposal-r2-' + uuid.uuid4().hex[:8])
    directory.mkdir(parents=True)
    request = {'model': 'mimo-v2.6-flash', 'max_tokens': 2048, 'thinking': {'type': 'disabled'},
               'messages': [{'role': 'user', 'content': prompt}]}
    (directory / 'evidence.json').write_text(packet_text)
    (directory / 'request.json').write_text(json.dumps(request, ensure_ascii=False, indent=2))
    url = os.environ['DOUGONG_PROVIDER_BASE'].rstrip('/') + '/v1/messages'
    req = urllib.request.Request(url, data=json.dumps(request).encode(), headers={
        'Content-Type': 'application/json', 'anthropic-version': '2023-06-01', 'x-api-key': os.environ['DOUGONG_PROVIDER_KEY']})
    print('PROPOSAL:', directory, flush=True)
    # Exactly one request. Network or validation failures stop without another candidate.
    with urllib.request.urlopen(req, timeout=180) as response:
        data = json.load(response)
        status = response.status
    (directory / 'response.json').write_text(json.dumps(data, ensure_ascii=False, indent=2))
    assert status == 200 and data.get('stop_reason') == 'end_turn'
    assert all(c['type'] == 'text' for c in data['content'])
    text = '\n'.join(c['text'] for c in data['content']).strip()
    if text.startswith('```') and text.endswith('```'):
        text = text[text.index('\n') + 1:-3].strip()
    header = parent[:parent.index('\n---', 3) + 4]
    assert text.startswith(header + '\n') and len(text.encode()) <= 1800 and text not in [parent, former]
    assert not re.search(r'shell-home|job-retention|ShellCommandPolicy|JobRegistry|named-home|unread-zero|listing-not-consumption', text, re.I)
    assert not re.search(r'tp-[a-z0-9]{35,}', packet_text + text)
    file = directory / 'SKILL.md'
    file.write_text(text)
    record = {'Schema': 'corpus-candidate.v1', 'ParentSkillHash': sha(parent), 'SkillHash': sha(text),
              'SkillFile': str(file.resolve()), 'EvidenceHash': sha(packet_text), 'Model': 'mimo-v2.6-flash', 'Split': 'development'}
    (directory / 'candidate.json').write_text(json.dumps(record, indent=2))
    (directory / 'provenance.json').write_text(json.dumps({'Round': 2, 'Requests': 1, 'Tools': 0, 'HttpStatus': status,
        'ThinkingMode': 'disabled', 'DerivedFromSkillHash': sha(former), 'PreviousProposal': str(previous.resolve()),
        'DevelopmentBatch': str(batch.resolve()), 'GeneratorHash': sha(Path(__file__).read_bytes()),
        'PacketHash': sha(packet_text), 'RequestHash': sha((directory / 'request.json').read_bytes()),
        'CandidateBytes': len(text.encode()), 'Usage': data.get('usage'), 'Activated': False}, indent=2))
    print('CANDIDATE:', directory / 'candidate.json', flush=True)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('previous', type=Path)
    parser.add_argument('batch', type=Path)
    parser.add_argument('--output-root', type=Path, default=Path('artifacts/evolution'))
    args = parser.parse_args()
    main(args.previous, args.batch, args.output_root)
