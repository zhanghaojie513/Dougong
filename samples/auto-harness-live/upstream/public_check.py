"""Execute a declared public Python entry in the existing isolated checker process."""
import contextlib
import importlib
import io
import json
from pathlib import Path
import re
import sys


def split_entry(entry):
    if not isinstance(entry, str) or not re.fullmatch(r'[A-Za-z]\w*(?:\.[A-Za-z]\w*)*:[A-Za-z]\w*', entry):
        raise ValueError('Expected a public module:callable')
    return entry.split(':')


def resolve(path, entry):
    module, name = split_entry(entry)
    root = Path(path.parts[0]).resolve()
    if not root.is_relative_to(Path.cwd()) or not path.resolve().is_relative_to(root):
        raise ValueError('Entry outside pinned tree')
    sys.path[:0] = [str(root / 'src'), str(root)]
    if module in ('croniter', 'faker'):
        sys.path.append(str(Path(__file__).resolve().parents[3]/'artifacts/upstream/deps38'))
    if module == 'qrcode':
        sys.path.append(str(Path(__file__).resolve().parents[3]/'artifacts/upstream/deps33'))
    if module == 'pydash':
        sys.path.append(str(Path(__file__).resolve().parents[3]/'artifacts/upstream/deps29'))
    if module == 'mpmath':
        # Git snapshots of mpmath lack the installed distribution metadata.
        from importlib import metadata
        version = metadata.version
        metadata.version = lambda package: '0.0.dev0' if package == 'mpmath' else version(package)
    package = importlib.import_module(module)
    if not getattr(package, '__file__', None) or not Path(package.__file__).resolve().is_relative_to(root):
        raise ValueError('Public module outside pinned tree')
    if hasattr(package, '__all__') and name not in package.__all__:
        raise ValueError('Entry is not publicly exported')
    fn = getattr(package, name)
    if not callable(fn):
        raise ValueError('Public entry is not callable')
    return fn


def call(fn, entry, sample):
    if isinstance(sample, list):
        args, kwargs = sample, {}
    elif (isinstance(sample, dict) and set(sample) == {'args', 'kwargs'}
          and isinstance(sample['args'], list) and isinstance(sample['kwargs'], dict)):
        args, kwargs = sample['args'], sample['kwargs']
    else:
        raise ValueError('Malformed public entry input')
    if entry in ('networkx.algorithms.community:louvain_communities', 'networkx.algorithms.community:greedy_modularity_communities'):
        import networkx as nx
        args = [nx.path_graph(args[0])]
    elif entry == 'networkx:rich_club_coefficient':
        import networkx as nx
        args = [nx.complete_graph(args[0])]
    elif entry == 'networkx:from_sparse6_bytes':
        args = [args[0].encode('latin1')]
    elif entry == 'qrcode:QRCode':
        try:
            qr = fn(*args, **kwargs)
        except Exception as exc:
            return '!' + type(exc).__name__
        return qr.box_size if 'box_size' in kwargs else qr.border
    elif entry == 'boltons.setutils:IndexedSet':
        try:
            s = fn()
            s.update(*args)
        except Exception as exc:
            return '!' + type(exc).__name__
        return list(s)
    elif entry == 'boltons.setutils:complement':
        op, left, right = args
        try:
            if op == 'in':
                return right in fn(left)
            a, b = fn(left), fn(right)
            return {'le': a <= b, 'ge': a >= b, 'lt': a < b, 'eq': a == b}[op]
        except Exception as exc:
            return '!' + type(exc).__name__
    elif entry == 'faker:Faker':
        f = fn()
        f.seed_instance(1)
        try:
            val = f.pyfloat(positive=True, max_value=args[0])
        except Exception as exc:
            return '!' + type(exc).__name__
        return type(val).__name__
    elif entry == 'pydash:index_of':
        kind, seq, target, start = args
        arr = range(seq) if kind == 'range' else seq
        try:
            return fn(arr, target, start)
        except Exception as exc:
            return '!' + type(exc).__name__
    elif entry == 'funcy:wrap_prop':
        import contextlib
        op, initial = args
        class Box:
            def __init__(self, v): self._v = v
            def _get(self): return self._v
            def _set(self, v): self._v = v
            def _del(self): self._v = None
            val = fn(contextlib.nullcontext())(property(_get, _set, _del))
        box = Box(initial)
        try:
            if op == 'del':
                del box.val
                return box._v
            if op == 'set':
                box.val = initial + 1
                return box.val
            return box.val
        except Exception as exc:
            return '!' + type(exc).__name__
    elif entry == 'cachetools:TTLCache':
        mode, keys = args
        c = fn(len(keys) + 2, 60)
        for k in keys:
            c[k] = k
        seen = []
        try:
            for k in c:
                seen.append(k)
                if mode == 'update':
                    c[k] = k * 10
                if len(seen) > len(keys) + 2:
                    break
        except Exception as exc:
            return '!' + type(exc).__name__
        return seen
    elif entry == 'pypdf.generic:ViewerPreferences':
        prefs = fn()
        try:
            prefs.num_copies = args[0]
        except Exception as exc:
            return '!' + type(exc).__name__
        return int(prefs.num_copies)
    elif entry == 'semver:Version':
        mode, *args = args
        if mode == 'eq_inf':
            v = fn(1, 2, 3)
            other = {'major': float('inf')} if args[0] == 'dict' else (1, float('inf'))
            try:
                return bool(v == other)
            except Exception as exc:
                return '!' + type(exc).__name__
        if mode == 'eq_tuple':
            v = fn(1, 2, 3)
            try:
                return bool(v == tuple(args))
            except Exception as exc:
                return '!' + type(exc).__name__
        if mode == 'bytearray':
            args[3:] = [bytearray(s, 'utf8') for s in args[3:]]
    try:
        result = fn(*args, **kwargs)
        if entry != 'croniter:croniter' and hasattr(result, '__next__'):
            result = list(result)
    except Exception as exc:
        return '!' + type(exc).__name__
    if entry == 'semver:Version':
        if mode == 'bump':
            result = result.bump_prerelease()
        result = str(result)
    elif entry == 'croniter:croniter':
        result = result.get_next(float)
    elif entry in ('networkx.algorithms.community:louvain_communities', 'networkx.algorithms.community:greedy_modularity_communities'):
        result = sorted(sorted(group) for group in result)
    elif entry == 'networkx:from_sparse6_bytes':
        result = result.number_of_nodes()
    elif entry == 'networkx:rich_club_coefficient':
        result = sorted(result.items())
    elif entry == 'pyparsing:delimited_list':
        result = result.parse_string('a,a').as_list()
    if entry == 'mpmath:zeta':
        result = float(result)
    # Existing references encode exceptions as !ClassName. Reject collisions.
    if isinstance(result, str) and result.startswith('!'):
        raise ValueError('Reserved exception marker in API result')
    return result


if __name__ == '__main__':
    path, entry = sys.argv[1:]
    samples = json.load(sys.stdin)
    with contextlib.redirect_stdout(io.StringIO()):
        fn = resolve(Path(path), entry)
        outputs = [call(fn, entry, sample) for sample in samples]
    print(json.dumps(outputs, allow_nan=False))
