"""Audit upstream commits even when earlier run artifacts have been removed."""
import importlib
import json
import re
import sys
from pathlib import Path

def audit(folder):
    number=int(folder.name.split('-')[-1])
    sys.path.insert(0,str(Path(__file__).resolve().parent/'upstream'))
    history={}
    for index in range(1,number):
        module=importlib.import_module('cases'+('' if index==19 else str(index)))
        for row in module.cases+module.train:
            for repo,rev,*_ in row[1:]:
                if not re.fullmatch('[0-9a-f]{5,40}',rev):
                    raise ValueError((repo,rev))
                history.setdefault((repo,rev),set()).add(index)
    overlaps={}
    for key,reference in json.loads((folder/'reference.json').read_bytes()).items():
        for g in reference['groups']:
            for (repo,rev),indices in history.items():
                if g['repo']==repo and g['fix'].startswith(rev):
                    overlaps.setdefault(key,set()).update(indices)
    return {k:sorted(v) for k,v in overlaps.items()}

if __name__=='__main__':
    overlaps=audit(Path(sys.argv[1]))
    print(json.dumps(overlaps))
    sys.exit(bool(overlaps))
