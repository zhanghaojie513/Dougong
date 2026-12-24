from zipfile import ZipFile
from pathlib import Path
import hashlib,json

def verify(d):
    training=json.loads((d/'training.json').read_bytes())
    archive=d.parent/(training['parent']+'-evidence.zip')
    if hashlib.sha256(archive.read_bytes()).hexdigest()!=training['archive']:raise ValueError('parent archive drift')
    batch=json.loads((d/'batch.json').read_bytes())
    held={Path(t['Plan']['Repository']).name for t in batch['Tasks']}
    with ZipFile(archive) as z:
        def read(path):return json.loads(z.read(path))
        def find(suffix):
            p,=[x for x in z.namelist() if x.endswith(suffix)]
            return p
        prior=read(find('/batch.json'))
        assert not held.intersection(Path(t['Plan']['Repository']).name for t in prior['Tasks'][:10])
        assert len(training['selection'])==len(batch['Experience'])
        for (key,summary),h in zip(training['selection'].items(),batch['Experience']):
            assert h['Summary']==summary
            row,=[r for r in prior['Tasks'][:10] if r['Id']==key]
            assert h['Commit']==row['Plan']['BaseCommit']
            for arm in ['baseline','candidate']:
                p=find('/'+key+'/'+arm+'/run.json')
                prefix=p[:-8]
                v=read(p)['validation']
                assert v['baseCommit']==h['Commit']
                path=prefix+v['id']+'/'
                assert json.loads(read(path+'baseline-behavior.json')['output'])==h['Before']
                after=read(path+'candidate-behavior.json')
                assert after['exitCode']==(10 if arm=='baseline' else 0)
                assert all(json.loads(after['output']))==(arm=='candidate')
                if arm=='candidate':
                    assert read(prefix+'request-1.json')['edits'][0]['group0']==h['Change']
                    assert h['After']==json.loads(after['output'])
