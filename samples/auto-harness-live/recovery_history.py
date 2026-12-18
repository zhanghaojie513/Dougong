"""Take only already graded successful paths from prior, unrelated host runs."""
from replay_omissions import read,sha,history
from pathlib import Path
import json,sys

def extract(base):
    rows=history(base/'projects-04')
    for folder in ['omission-01','boundaries-02','projects-03']:
        root,=[f.parent for f in (base/folder).glob('.dougong-desktop/auto-harness/service/*/contract.json')]
        for p in sorted(root.glob('executions/*.json')):
            x=read(p);r=x['score'];e=r['executionEvidence']
            if not r['passed'] or e['rejectedEdits']!=1:continue
            t=e['trace']
            assert p.stem==r['evidenceId'] and sha(x['output'])==t['outputHash']==t['calls'][-1]['contentHash']
            assert all(c['passed'] and c['evidenceId']==p.stem for c in r['checks'])
            r['feedback']=''
            rows.append(r)
    return rows

if __name__=='__main__':
    assert __debug__
    with Path(sys.argv[2]).open('x') as f:json.dump(extract(Path(sys.argv[1])),f)
