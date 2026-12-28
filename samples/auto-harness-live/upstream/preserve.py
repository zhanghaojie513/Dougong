"""Isolated declaration probes using literal inputs plus a closed set of adapters."""
import contextlib, hashlib, importlib, io, json, math, random, runpy, sys
from collections.abc import Iterator
from pathlib import Path

path, name=sys.argv[1:]
file=Path(path)
cases=json.load(sys.stdin)
sys.path.insert(0,file.parts[0])
with contextlib.redirect_stdout(io.StringIO()):
    if path.startswith('pydash/src/'):
        deps=Path(__file__).resolve().parents[3]/'artifacts/upstream/deps29'
        if hashlib.sha256((deps/'typing_extensions.py').read_bytes()).hexdigest()!='433d11d170d3a24d2eb065ebc1bfe848cea7e3d7ce68567ab52bea2d4c2f7ed8':
            raise ValueError('Dependency drift')
        sys.path[:0]=[str(deps),'pydash/src']
        fn=getattr(importlib.import_module('pydash.'+file.stem),name)
    elif path.startswith('more-itertools/'):
        fn=getattr(importlib.import_module('more_itertools.'+file.stem),name)
    else:
        fn=runpy.run_path(path)[name]
results=[]
for sample in cases:
    data=sample if isinstance(sample,dict) else dict(args=sample)
    random.seed(data.get('seed',0))
    sys.stdin=io.StringIO(data.get('stdin',''))
    with contextlib.redirect_stdout(io.StringIO()) as printed:
        args=list(data.get('args',[]))
        if 'callable' in data:
            args.insert(data.get('position',0),dict(ceil=math.ceil,floor=math.floor,truth=bool)[data['callable']])
        result=fn(*args)
        if 'insert' in data:
            for pair in data['insert']:
                result.insert(*pair)
            result=list(result)
        if 'find' in data:
            result=result.find(data['find'])
        if isinstance(result,Iterator):
            result=list(result)
        results.append([result,printed.getvalue()])
print(json.dumps(results,allow_nan=False))
