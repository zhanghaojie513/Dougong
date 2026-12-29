"""Study 39 preservation inputs for declarations across diverse repositories."""
import contextlib
import importlib
import sys
import types
from pathlib import Path


def _stub_pymaging():
    if 'pymaging' in sys.modules:
        return
    pymaging = types.ModuleType('pymaging')
    class _Img:
        @classmethod
        def new(cls, mode, w, h, bg):
            return (w, h)
    pymaging.Image = _Img
    colors = types.ModuleType('pymaging.colors')
    colors.RGB = 'RGB'
    formats = types.ModuleType('pymaging.formats')
    class _Reg:
        formats = []
        names = {}
        @classmethod
        def _populate(cls): pass
        @classmethod
        def register(cls, fmt): cls.formats.append(fmt)
    formats.registry = _Reg
    shapes = types.ModuleType('pymaging.shapes')
    shapes.Line = lambda *a, **kw: a
    webcolors = types.ModuleType('pymaging.webcolors')
    webcolors.Black, webcolors.White = 0, 255
    png_pkg = types.ModuleType('pymaging_png')
    png_mod = types.ModuleType('pymaging_png.png')
    png_mod.PNG = 'PNG'
    for k, v in [('pymaging', pymaging), ('pymaging.colors', colors), ('pymaging.formats', formats),
                 ('pymaging.shapes', shapes), ('pymaging.webcolors', webcolors),
                 ('pymaging_png', png_pkg), ('pymaging_png.png', png_mod)]:
        sys.modules[k] = v


def load39(file, name):
    repo = file.parts[0]
    root = Path(__file__).resolve().parents[3] / 'artifacts/upstream'
    if repo == 'python-qrcode':
        sys.path[:0] = ['python-qrcode', str(root / 'deps33')]
        if file.name == 'pure.py':
            _stub_pymaging()
    elif repo == 'faker':
        sys.path[:0] = ['faker', str(root / 'deps38')]
    elif repo == 'boltons':
        sys.path.insert(0, 'boltons')
    elif repo == 'Python':
        sys.path.insert(0, 'Python')
    parts = list(file.with_suffix('').parts[1:])
    if parts[-1] == '__init__':
        parts = parts[:-1]
    return getattr(importlib.import_module('.'.join(parts)), name)


def probe39(repo, name, fn, args):
    value = args[0]
    if repo == 'python-qrcode':
        if name == 'make':
            from qrcode.image.base import BaseImage
            class _FakeImg(BaseImage):
                def new_image(self, **kw): return None
                def drawrect(self, r, c): pass
            return fn(value, image_factory=_FakeImg).pixel_size
        if name == 'QRCode':
            qr = fn(border=value)
            return qr.border
        if name == 'BaseImage':
            class _Sub(fn):
                def new_image(self, **kw): return None
            return _Sub(border=value, width=4, box_size=2).pixel_size
        if name == 'PymagingImage':
            return fn(border=value, width=4, box_size=2).pixel_size
        return fn(*args)
    if repo == 'boltons':
        if name in ('OrderedMultiDict', 'FastIterOrderedMultiDict'):
            return fn(value).getlist('a')
        if name == 'IndexedSet':
            return list(fn(value))
        if name == 'complement':
            return 'z' in fn(value)
        if name == '_norm_args_notimplemented':
            inc, exc = fn(set(value))
            return [sorted(inc), exc]
        if name == '_ComplementSet':
            return 'z' in fn(excluded=set(value))
        if name == 'sub_member_match':
            import re
            return fn(re.match(r'((\w+utils)\.[a-zA-Z0-9_.]+)', value))
        return fn(*args)
    if repo == 'faker':
        from faker import Generator
        if name == 'RandomColor':
            return fn(seed=value).generate()
        g = Generator()
        g.seed_instance(1)
        p = fn(g)
        if hasattr(p, 'pyfloat'):
            return type(p.pyfloat(positive=True, max_value=value)).__name__
        return p.bban()[:4]
    if repo == 'Python':
        if name == 'generate_key':
            pub, priv = fn(value)
            return [pub[0], pub[3] > 0, priv[1] > 0]
        return fn(*args)
    if repo == 'funcy':
        if name == 'update_wrapper':
            def target(): return value
            def wrapper(): return target()
            wrapped = fn(wrapper, target)
            return [wrapped.__name__, wrapped()]
        if name == 'cached_property':
            class _Box:
                @fn
                def item(self): return value + 1
            return _Box().item
        if name == 'wrap_prop':
            class _Box:
                def __init__(self, v): self._v = v
                val = fn(contextlib.nullcontext())(property(lambda s: s._v))
            return _Box(value).val
    if repo == 'cachetools':
        c = fn(value, 60) if name == 'TTLCache' else fn(value, lambda k, v, t: t + 10) if name == 'TLRUCache' else fn(value)
        c['k'] = value
        return [c.maxsize, c['k']]
    if repo == 'python-semver':
        if name == 'cmd_compare':
            from argparse import Namespace
            return fn(Namespace(version1=args[0], version2=args[1]))
        if name == '_comparator':
            from semver import Version
            cmp = fn(lambda a, b: a.compare(b) == 0)
            return bool(cmp(Version.parse(args[0]), Version.parse(args[1])))
        return fn(*args)
    if repo == 'networkx':
        import networkx as nx
        if name == 'from_graph6_bytes':
            return fn(value.encode('latin1')).number_of_nodes()
        if name == 'data_to_n':
            n, rest = fn(value)
            return [n, list(rest)]
        if name == '_generate_sparse6_bytes':
            return b''.join(fn(nx.path_graph(value), None, False)).decode('latin1')
        if name == 'from_sparse6_bytes':
            return fn(value.encode('latin1')).number_of_nodes()
        if name == 'to_sparse6_bytes':
            return fn(nx.path_graph(value), header=False).decode('latin1')
        if name in ('cut_size', 'volume', 'normalized_cut_size'):
            g = nx.path_graph(value)
            return float(fn(g, {0, 1}, {2, 3})) if name != 'volume' else float(fn(g, {0, 1}))
        if name == 'rich_club_coefficient':
            return sorted(fn(nx.complete_graph(value), normalized=False).items())
        if name in ('greedy_modularity_communities', 'naive_greedy_modularity_communities'):
            return [sorted(c) for c in fn(nx.path_graph(value))]
        if name == 'modularity':
            g = nx.path_graph(value)
            return round(float(fn(g, [{0, 1}, set(range(2, value))])), 6)
    if repo == 'wcwidth':
        if name == 'bisearch':
            return fn(value, ((10, 20), (30, 40)))
        if name == '_grapheme_cluster_break':
            return fn(value).name
        if name in ('_simple_break_check', '_should_break'):
            from wcwidth.grapheme import GCB
            prev, curr = GCB[args[0]], GCB[args[1]]
            res = fn(prev, curr) if name == '_simple_break_check' else fn(prev, curr, args[2], args[3], 0)
            return None if res is None else [res.should_break, res.ri_count]
        if name == 'BreakResult':
            r = fn(*args)
            return [r.should_break, r.ri_count]
        return fn(*args)
    return fn(*args)
