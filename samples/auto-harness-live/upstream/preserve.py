"""Isolated declaration probes using literal inputs plus a closed set of adapters."""
import contextlib, hashlib, importlib, io, json, math, random, runpy, sys
from collections.abc import Iterable, Iterator
from pathlib import Path

path, name=sys.argv[1:]
file=Path(path)
cases=json.load(sys.stdin)
sys.path.insert(0,file.parts[0])
with contextlib.redirect_stdout(io.StringIO()):
    sys.path.insert(0,str(Path(__file__).resolve().parent))
    from fixture37 import load,probe
    from fixture38 import load38,probe38
    from fixture39 import load39,probe39
    new_repo = file.parts[0] in ('pyparsing','pypdf','croniter')
    study39_repo = file.parts[0] in ('python-qrcode','boltons','faker') or path.startswith('Python/ciphers/')
    if study39_repo:
        fn=load39(file,name)
    elif new_repo:
        fn=load38(file,name)
    elif path.startswith(('networkx/','wcwidth/','python-semver/')):
        fn=load(path,name)
        if path.startswith('networkx/'):
            import networkx as nx
    elif path.startswith('pydash/src/'):
        deps=Path(__file__).resolve().parents[3]/'artifacts/upstream/deps29'
        if hashlib.sha256((deps/'typing_extensions.py').read_bytes()).hexdigest()!='433d11d170d3a24d2eb065ebc1bfe848cea7e3d7ce68567ab52bea2d4c2f7ed8':
            raise ValueError('Dependency drift')
        sys.path[:0]=[str(deps),'pydash/src']
        fn=getattr(importlib.import_module('pydash.'+file.stem),name)
    elif path.startswith(('cachetools/','funcy/','mpmath/')):
        if path.startswith('cachetools/'):
            sys.path.insert(0,'cachetools/src')
            import cachetools
            fn=getattr(cachetools,name)
        else:
            if path.startswith('mpmath/'):
                import types, importlib.metadata
                version=types.ModuleType('mpmath._version')
                version.__version__='0.0.dev0'
                sys.modules[version.__name__]=version
                original_version=importlib.metadata.version
                importlib.metadata.version=lambda key:version.__version__ if key=='mpmath' else original_version(key)
                import mpmath as mp
            fn=getattr(importlib.import_module('.'.join(file.with_suffix('').parts[1:])),name)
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
        if study39_repo or name in ('generate_key','update_wrapper','cached_property','wrap_prop','RRCache',
                'cmd_compare','_comparator','from_graph6_bytes','data_to_n','_generate_sparse6_bytes',
                'from_sparse6_bytes','to_sparse6_bytes','cut_size','volume','normalized_cut_size',
                'rich_club_coefficient','greedy_modularity_communities','naive_greedy_modularity_communities',
                'modularity','bisearch','_grapheme_cluster_break','_is_extended_pictographic','_is_incb_linker',
                '_is_incb_consonant','_is_incb_extend','BreakResult','_simple_break_check','_should_break',
                '_iter_graphemes_python','_find_cluster_start','iter_graphemes_reverse'):
            result=probe39(file.parts[0],name,fn,args)
        elif new_repo or name in ('_clip_simple','_clip_painter','_HyperlinkResult','_process_hyperlink',
                'TerminalOverrides','SequenceTextWrapper','cmd_bump','louvain_partitions','louvain_communities',
                '_convert_multigraph','_neighbor_weights','_one_level'):
            result=probe38(file.parts[0],name,fn,args)
        elif name=='NetworkXError':result=str(fn(*args))
        elif name in ('empty_graph','ladder_graph','circular_ladder_graph'):
            graph=fn(*args)
            result=[list(graph),sorted(graph.edges())]
        elif name in ('average_clustering','clustering','square_clustering'):
            result=fn(nx.cycle_graph(*args))
        elif name=='asyn_fluidc':
            result=sorted(sorted(c) for c in fn(nx.path_graph(*args),1,seed=3))
        elif name=='_DefaultSize':result=fn()[args[0]]
        elif name in ('Cache','TTLCache','TLRUCache'):
            if name=='TLRUCache':args.append(lambda k,v,t:t+10)
            cache=fn(*args)
            cache['x']=args[0]
            result=[cache.maxsize,cache['x'],cache.currsize]
        elif name=='cond':result=fn([(bool,abs)])(*args)
        elif name=='join_with':result=fn(sum,*args)
        elif name=='_cut_iter':result=fn(*args[:-1],iter(args[-1]))
        elif name=='chebT':
            import itertools
            result=list(itertools.islice(fn(mp.mp,*args),4))
        elif name=='chebyfit':result=list(map(float,fn(mp.mp,lambda x:x*x,[-1,1],*args)))
        elif name=='mpf_expint':result=fn(args[0],mp.mpf(args[1])._mpf_,53)
        elif name=='MDNewton':
            result=str(fn(mp.mp,lambda x:x,args,norm=abs,verbose=False).x0)
        elif name=='_matrix':
            matrix=type('ProbeMatrix',(fn,),dict(ctx=mp.mp,convert=mp.mp.convert))(*args)
            result=[matrix.rows,matrix.cols]
        elif name=='MatrixMethods':
            class Probe(fn):
                convert=staticmethod(mp.mp.convert)
                one=mp.mp.one
                zero=mp.mp.zero
            result=str(Probe().eye(*args))
        else:result=probe(file.parts[0],name,fn,args)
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
