"""Load pinned third-party source trees without site packages."""
import fractions
import hashlib
import importlib
import math
import sys
from pathlib import Path


def load(file, api):
    path = Path(file)
    repo = path.parts[0]
    if repo == 'networkx':
        # Older NetworkX checkouts use the pre-3.9 gcd alias and decorator 4.
        deps = Path(__file__).resolve().parents[3] / 'artifacts/upstream/deps37'
        if hashlib.sha256((deps/'decorator.py').read_bytes()).hexdigest() != '690f0ecdcf842b6eb1053397551e40fbc4b3831f7dfdb85a7b165218d9f7f187':
            raise ValueError('Dependency drift')
        sys.path.append(str(deps))
        fractions.gcd = math.gcd
        # The 2017 drawing package imports pkg_resources even for DAG queries.
        if Path("networkx/networkx/release.py").exists():
            import types
            sys.modules["networkx.drawing"] = types.ModuleType("networkx.drawing")
        import collections.abc
        for key in ('Mapping','Set','Iterable'):
            setattr(collections,key,getattr(collections.abc,key))
    if repo == 'python-semver':
        if len(path.parts)==2:
            return getattr(importlib.import_module(path.stem),api)
        sys.path.insert(0, str(path.parents[1]))
    parts = path.with_suffix('').parts[2 if repo == 'python-semver' else 1:]
    return getattr(importlib.import_module('.'.join(parts)), api)


def version_case(version, args):
    if args[0] == 'slice':
        return version(1, 2, 3)[slice(*args[1:])]
    if args[0] == 'compatible':
        return version(1, 2, 3, args[1]).is_compatible(version(1, 2, 3, args[2]))
    if args[0] in ('bytes', 'text'):
        fields = [x.encode() for x in args[1:]] if args[0] == 'bytes' else args[1:]
        return str(version(1, 2, 3, *fields))
    return str(version(*args))


def probe(repo, name, fn, args):
    if repo == 'python-semver':
        if name in ('Version', 'VersionInfo'):
            return str(fn(*args))
        if name == 'cmd_compare':
            from argparse import Namespace
            return fn(Namespace(version1=args[0], version2=args[1]))
    if repo == 'networkx':
        import random
        import networkx as nx
        if name == 'nonisomorphic_trees':
            return [sorted(g.edges()) for g in fn(*args)]
        if name == '_select_jd_trees' or name == '_random_unlabeled_rooted_tree':
            return fn(*args, [0, 1], random.Random(4))
        if name == 'random_unlabeled_rooted_tree':
            return sorted(fn(*args,seed=4).edges())
        if name in ('_layout_to_graph', '_to_nx'):
            return sorted(fn(*args).edges())
        if name.startswith('weisfeiler_lehman_'):
            return fn(nx.path_graph(*args),iterations=2)
        if name in ('find_asteroidal_triple','is_at_free','create_component_structure'):
            return fn(nx.path_graph(*args))
        if name == 'scale_free_graph':
            return sorted(fn(*args,seed=3).edges())
        if name in ('is_valid_directed_joint_degree','directed_joint_degree_graph'):
            n=args[0]
            inputs=([1]*n,[1]*n,{1:{1:n}})
            if name=='directed_joint_degree_graph':
                return sorted(fn(*inputs,seed=3).edges())
            return fn(*inputs)
        if name in ('dag_longest_path','dag_longest_path_length','is_directed_acyclic_graph',
                    'transitive_reduction','topological_sort'):
            result=fn(nx.path_graph(*args,create_using=nx.DiGraph()))
            return sorted(result.edges()) if name=='transitive_reduction' else result
    if repo == 'mpmath':
        import mpmath as mp
        if name == '_airy_zero':
            return float(fn(mp.mp,0,args[0],0))
        if name in ('airyaizero','airybizero','zeta'):
            # Older defun decorators register methods on the context and return None.
            if fn is None:
                return float(getattr(mp.mp,name)(*args))
            return float(fn(mp.mp,*args))
        if name in ('mpf_zeta','mpf_gamma'):
            return fn(mp.mpf(args[0])._mpf_,53)
        if name in ('mpc_zeta','mpc_gamma'):
            return fn(mp.mpc(args[0],1)._mpc_,53)
    if repo == 'wcwidth' and name in ('TextSizing','_text_sizing_clip'):
        from wcwidth.text_sizing import TextSizing,TextSizingParams
        values=(TextSizingParams(),args[0],'\x07')
        if name=='TextSizing':
            return fn(*values)
        cells=[]
        size=fn(TextSizing(*values),0,0,6,' ',1,False,lambda *a:cells.append(a))
        return [size,cells]
    if repo == 'funcy':
        if name=='_make_lookuper':
            return fn(args[0])(lambda:{1:args[1]})(1)
        if name=='has_arg_types':
            return fn((lambda x:x) if args[0] else (lambda:1))
        if name=='wraps':
            def wrapper(x):
                return x
            return fn(abs if args[0] else len)(wrapper).__name__
    return fn(*args)
