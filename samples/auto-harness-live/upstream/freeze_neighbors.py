"""Freeze independent behavior for non-target declarations in clean parent trees."""
import json, subprocess, tempfile
from pathlib import Path
from verify import score, digest

def attach(folder, neighbors):
    manifest=folder/'batch.json'
    batch=json.loads(manifest.read_bytes())
    refs=json.loads((folder/'reference.json').read_bytes())
    for task,entry in zip(batch['Tasks'],neighbors,strict=True):
        if entry is None:continue
        path,api,args=entry
        target,=refs[task['Id']]['groups']
        case=dict(repo=target['repo'],path=target['repo']+'/'+path if path else target['path'],api=api,args=args)
        plan=task['Plan']
        if (case['path'],api)==(target['path'],target['api']):
            raise ValueError('Neighbor overlaps target')
        with tempfile.TemporaryDirectory() as tmp:
            subprocess.run(['git','clone','--no-hardlinks','-q',plan['Repository'],tmp],check=True)
            if subprocess.check_output(['git','-C',tmp,'rev-parse','HEAD'],text=True).strip()!=plan['BaseCommit']:
                raise ValueError('Snapshot drift')
            expected=score(Path(tmp).resolve(),case)
            if len(expected)!=len(args) or any(str(v).startswith('!') for v in expected):
                raise ValueError((api,expected))
        case['expected']=expected
        syntax,smoke=plan['PreflightChecks'][:2]
        plan['PreflightChecks']=[syntax,smoke,dict(smoke,Name='neighbor',Arguments=[*smoke['Arguments'][:-1],json.dumps(case)])]
        print(task['Id'],api,expected)
    manifest.write_text(json.dumps(batch,indent=2))
