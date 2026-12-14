"""Audit identifiers/credential patterns in a frozen development proposal and batch.
Identifier absence is a narrow check, not proof against all information leakage.
"""
import argparse
import hashlib
import json
from pathlib import Path
import re


def read(path):
    return json.loads(path.read_text())


def audit(batch, split="development"):
    manifest = read(batch / 'manifest.json')
    report = read(batch / 'report.json')
    assert split in ['development', 'validation']
    assert report['Complete'] and manifest['Split'] == report['Split'] == split
    assert len(report['Trials']) == report['ExpectedTrials'] == 8
    catalog_path = Path(__file__).with_name('catalog.json')
    catalog_bytes = catalog_path.read_bytes()
    assert hashlib.sha256(catalog_bytes).hexdigest().upper() == manifest['CatalogSha256']
    catalog = json.loads(catalog_bytes)
    def markers(tasks):
        return ([t['Id'] for t in tasks] + [Path(t['TargetBefore']['Path']).name for t in tasks]
                + [c for t in tasks for cases in t['Cases'].values() for c in cases if '-' in c])
    proposal_identifiers = markers([t for t in catalog['Tasks'] if t['Split'] != 'development'])
    identifiers = markers([t for t in catalog['Tasks'] if t['Split'] not in ['development', split]])
    proposal = Path(manifest['CandidateManifest']).parent
    requests = sorted(batch.glob('*/repeat-*/*/repair/request-*.json'))
    proposal_requests = sorted(proposal.glob('request*.json'))
    assert len(proposal_requests) == 1
    for file in requests + proposal_requests:
        blocked = proposal_identifiers if file in proposal_requests else identifiers
        content = json.dumps(read(file), ensure_ascii=False)
        assert not any(identifier in content for identifier in blocked), 'Reserved identifier found in ' + str(file)
    for base in [batch, proposal]:
        for file in base.rglob('*'):
            if file.is_file() and file.suffix in ['.json', '.jsonl', '.md', '.txt', '.py', '.cs']:
                assert not re.search(r'tp-[a-z0-9]{35,}', file.read_text()), 'Credential pattern found in ' + str(file)
    result = {'Schema': 'corpus-boundary-audit.v1', 'Split': split, 'RepairRequests': len(requests), 'ProposalRequests': 1,
              'ReservedTaskFileAndSpecificCaseIdentifiersAbsent': True, 'GenericCaseWordsNotUsedAsLeakIndicators': True,
              'CredentialPatternsAbsent': True, 'CatalogHashMatches': True,
              'ScoredTrials': sum(t['Status'] in ['passed', 'task-failed'] for t in report['Trials']),
              'UnscoredTrials': sum(t['Status'] not in ['passed', 'task-failed'] for t in report['Trials']),
              'Limitation': 'Identifier/pattern audit only; not a universal leakage or secret detector.'}
    (batch / 'boundary-audit.json').write_text(json.dumps(result, indent=2) + '\n')
    return result


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('batch', type=Path)
    parser.add_argument('--split', choices=['development', 'validation'], default='development')
    args = parser.parse_args()
    print(json.dumps(audit(args.batch, args.split), indent=2))
