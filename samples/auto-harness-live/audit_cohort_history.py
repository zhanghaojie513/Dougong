"""Audit upstream commits even when earlier run artifacts have been removed."""
import importlib
import json
import re
import sys
from pathlib import Path

def audit(folder):
    match=re.match(r'^study-(\d+)\b',folder.name)
    if not match:
        raise ValueError(f'Unexpected study folder name: {folder.name}')
    number=int(match.group(1))
    upstream=Path(__file__).resolve().parent/'upstream'
    upstream_str=str(upstream)
    if upstream_str not in sys.path:
        sys.path.insert(0,upstream_str)
    history={}
    for index in range(1,number):
        mod_name='cases' if index==19 else f'cases{index}'
        if not (upstream/(mod_name+'.py')).exists():
            continue
        module=importlib.import_module(mod_name)
        for row in module.cases+module.train:
            for repo,rev,*_ in row[1:]:
                rev_low=rev.lower()
                if not re.fullmatch('[0-9a-f]{5,40}',rev_low):
                    raise ValueError((repo,rev))
                history.setdefault((repo,rev_low),set()).add(index)
    overlaps={}
    for key,reference in json.loads((folder/'reference.json').read_bytes()).items():
        for g in reference['groups']:
            fix_low=g['fix'].lower()
            for (repo,rev),indices in history.items():
                if g['repo']==repo and (fix_low.startswith(rev) or rev.startswith(fix_low)):
                    overlaps.setdefault(key,set()).update(indices)
    return {k:sorted(v) for k,v in overlaps.items()}

if __name__=='__main__':
    overlaps=audit(Path(sys.argv[1]))
    print(json.dumps(overlaps))
    sys.exit(bool(overlaps))
