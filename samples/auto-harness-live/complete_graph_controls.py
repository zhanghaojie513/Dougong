"""Keep the original random checks and supplement any unreachable branch with a registered control."""
from pathlib import Path
import json,sys
from replay_omissions import read
base=Path(sys.argv[1])
manifest={p['Id']:p for p in read(base/'manifest.json')}
extra=read(base/'extra.json')
for p in extra:
    key=p['Id']
    missing=set(p['Files'])-{t['Module'] for t in p['Tests']}
    print(key,'registered controls added',len(missing))
    for module in sorted(missing):
        p['Tests'].append(next(r for r in manifest[key]['Tests'] if r['Module']==module))
with (base/'extended.json').open('x') as f:json.dump(extra,f)
