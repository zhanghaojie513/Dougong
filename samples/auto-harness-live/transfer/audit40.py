"""Read-only verification of Study 40, using the local sealed archives. No model or checkout required."""
import hashlib
import json
import sys
import tempfile
import zipfile
from pathlib import Path

sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
from score_ablation import collect, passed, read, require, summarize
from run_paired import sha
from run import verify_inputs

base=Path('artifacts/transfer40')
history=Path('docs/auto-harness-history/study-40')

def verify():
    seen=set()
    receipts=read(history/'receipts.json')
    for name,root in [('initial',base),('replication',base/'replication')]:
        archive=root/'receipts.zip'
        pin=receipts[name]
        require(sha(archive)==pin['archive'],archive)
        with tempfile.TemporaryDirectory() as tmp,zipfile.ZipFile(archive) as z:
            require(len(z.namelist())==pin['files'] and z.testzip() is None,name)
            with z.open(str(root/'seal.json')) as f:
                raw=f.read()
                require(hashlib.sha256(raw).hexdigest()==pin['seal'],name)
                frozen=json.loads(raw)
            for filename,digest in frozen.items():
                key=next((k for k in z.namelist() if filename.endswith('/'+k)),None)
                require(key and hashlib.sha256(z.read(key)).hexdigest()==digest,filename)
            # Read receipts only. Never execute files from an archived run.
            for key in z.namelist():
                if key.startswith(str(base)+'/') and key.endswith(('.json','.start','.diff')):
                    z.extract(key,tmp)
            local=Path(tmp)/root
            result=read(local/'results.json')
            require(result==read(history/(name+'.json')),name)
            require(result['seal']==pin['seal'] and result['batch']==sha(local/'test/transfer.json')==pin['batch'],name)
            if name=='initial':
                learning=[]
                for job in result['acquisition']:
                    key=job['id']
                    r=collect(local/'learn',local/'learn/batch.json',key,'cold',[],seen,set())
                    require(dict(id=key,**r)==job and passed(r),key)
                    learning.append(job)
            require(result['acquisition']==learning,name)
            batch=read(local/'test/transfer.json')
            require(len(batch['Experience'])==len(learning),name)
            for lesson,row in zip(batch['Experience'],learning,strict=True):
                require(hashlib.sha256(lesson['Change'].encode()).hexdigest().upper()==row['patch'] and
                        lesson['After']==row['bits'],row['id'])
            for part in [result]+([result['newRepositories']] if 'newRepositories' in result else []):
                for row in part['rows']:
                    key=row['id']
                    for arm in ('cold','summary','strategy'):
                        observed=collect(local/'test',local/'test/transfer.json',key,arm,row['strategy']['lessons'],seen,set())
                        require(observed==row[arm],(name,key,arm))
                    verify_inputs(row)
                for metric,value in summarize(part['rows']).items():
                    require(part[metric]==value,metric)
            print(name,'verified')
    require(len(seen)==68,'Dispatch count')
    print(len(seen),'unique dispatches')

if __name__=='__main__': verify()
