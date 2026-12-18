"""Reproduce the original faulty submission, using only the previous public example for discovery."""
import hashlib
import json
from pathlib import Path
import sys

base=Path(sys.argv[1])
target=Path(sys.argv[2])
case,=[p for p in json.loads((base/'manifest.json').read_bytes()) if p['Id']=='run-length']
case['Files']=json.loads((base/'probe-candidate/run-length.json').read_bytes())
case['Examples'][0]['Relation']='rename-symbol'
seed=case['Examples'][0]
case['Examples'].append(dict(Module='encode.js',Input=seed['Expected'],Expected=seed['Input'],Relation='rename-symbol'))
target.mkdir(parents=True,exist_ok=False)
data=json.dumps([case]).encode()
(target/'manifest.json').write_bytes(data)
(target/'freeze.json').write_text(json.dumps(dict(digest=hashlib.sha256(data).hexdigest().upper(),split=['diagnostic'])))
