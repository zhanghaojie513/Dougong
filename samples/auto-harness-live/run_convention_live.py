"""Independent real-client counterfactual diagnostic, excluded from promotion."""
import fcntl, json, os, sys
from pathlib import Path
from run_ablation import base, study, sha, seal, run, orders, number

home=base/f'ablation{number}'
manifest=home/'diagnostic.json'

def inputs():
    folder,=home.glob('convention-*')
    offline=json.loads((folder/'results.json').read_bytes())
    if offline['passed']!={'cold':4,'summary':8,'strategy':8}:
        raise ValueError('Missing offline control')
    cases=sorted(folder.glob('*/batch.json'))
    if len(cases)!=8:
        raise ValueError('Incomplete diagnostic')
    files=[Path(__file__).resolve(),seal,folder/'results.json',*cases,*(p.parent/'reference.json' for p in cases)]
    return cases,{str(p):sha(p) for p in files}

if __name__=='__main__':
    os.umask(0o077)
    with (base/f'{study.name}.scheduler.lock').open('a') as lock:
        if sys.argv[1]=='seal':
            with manifest.open('x') as stream:
                json.dump(inputs()[1],stream,indent=2)
            print(sha(manifest))
        else:
            fcntl.flock(lock,fcntl.LOCK_EX)
            if len(list(study.glob('*/wall/*.json')))!=30:
                raise ValueError('Finish development first')
            for i,batch in enumerate(inputs()[0]):
                if sha(manifest)!=sys.argv[1] or inputs()[1]!=json.loads(manifest.read_bytes()):
                    raise ValueError('Diagnostic drift')
                print(batch.parent.name,flush=True)
                run(home/batch.parent.name,batch,'sample',orders[i%6])
