"""Isolated declaration probes using literal inputs plus a closed set of adapters."""
import contextlib, hashlib, importlib, io, json, math, random, runpy, sys
from collections.abc import Iterable, Iterator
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
        if 'from six' in file.read_text():
            compat=Path(__file__).resolve().parents[3]/'artifacts/upstream/deps33'
            if hashlib.sha256((compat/'six.py').read_bytes()).hexdigest()!='c51c91f703d3d4b3696c923cb5fec213e05e75d9215393befac7f2fa6a3904df':
                raise ValueError('Dependency drift')
            sys.path.append(str(compat))
        fn=getattr(importlib.import_module('more_itertools.'+file.stem),name)
    elif path.startswith('toolz/'):
        import types
        package=types.ModuleType('toolz')
        package.__path__=[str(Path('toolz/toolz').resolve())]
        sys.modules['toolz']=package
        fn=runpy.run_path(path)[name]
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
            fns=dict(ceil=math.ceil,floor=math.floor,truth=bool,add=lambda a,b:a+b,abs=abs,neg=lambda x:-x,gt=lambda a,b:a>b)
            args.insert(data.get('position',0),fns[data['callable']])
        result=fn(*args)
        if 'call' in data:
            result=result(*data['call'])
        if 'insert' in data:
            for pair in data['insert']:
                result.insert(*pair)
            result=list(result)
        if 'find' in data:
            result=result.find(data['find'])
        if 'attrs' in data:
            result=[getattr(result,a) for a in data['attrs']]
        if 'weak_ids' in data:
            class _Obj:pass
            objs=[_Obj() for _ in range(data['weak_ids'])]
            result=[result.get(o) for o in objs]
        def materialize(value):
            if isinstance(value,Iterator) or (isinstance(value,Iterable) and not isinstance(value,(str,bytes,dict,list,tuple))):
                return [materialize(x) for x in value]
            if isinstance(value,(list,tuple)) and any(isinstance(x,(Iterable,)) and not isinstance(x,(str,bytes,dict)) for x in value):
                return [materialize(x) for x in value]
            return value
        result=materialize(result)
        results.append([result,printed.getvalue()])
print(json.dumps(results,allow_nan=False))
