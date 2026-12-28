"""Isolated host check. Never read grading inputs or produce model feedback."""
import json,sys,subprocess
from pathlib import Path

def syntax():
    paths=subprocess.check_output(['git','diff','--cached','--name-only','-z']).decode().split('\0')
    for name in filter(None,paths):
        path=Path(name)
        if path.suffix!='.py' or not path.resolve().is_relative_to(Path.cwd()):
            raise ValueError('Unexpected candidate path')
        compile(path.read_bytes(),name,'exec',dont_inherit=True)

if __name__=='__main__':
    if sys.argv[1]=='syntax':
        syntax()
    elif sys.argv[1]=='smoke':
        sys.path.insert(0,str(Path(__file__).resolve().parent))
        from verify import score,bitmap
        case=json.loads(sys.argv[2])
        if not all(bitmap(score(Path.cwd(),case),case['expected'])):
            raise ValueError('Preserved behavior changed')
    else:
        raise ValueError('Unknown check')
