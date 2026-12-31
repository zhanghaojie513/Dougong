"""Execute only inside verify.score's read/write/network sandbox. No answer key here."""
import io, json, sys, itertools, contextlib
from pathlib import Path

repo, = sys.argv[1:]
sys.path[:0] = [str(Path.cwd()/'src'), str(Path.cwd())]

def call(x):
    if repo == 'python-dotenv':
        from dotenv.main import DotEnv
        data = DotEnv(None, stream=io.StringIO(x))
        first = data.dict()
        return [first, first is data.dict()]
    if repo == 'schedule':
        from schedule import Scheduler
        scheduler = Scheduler()
        for n in x:
            scheduler.every().next_run = n
        return scheduler.next_run
    if repo == 'hpack':
        from hpack import Encoder
        return Encoder().encode([tuple(x)], huffman=False).hex()
    if repo == 'loguru':
        from loguru import logger
        class FalsyError(Exception):
            def __bool__(self): return False
        logger.remove()
        out = io.StringIO()
        logger.add(out, format='{message}', diagnose=False, backtrace=False, colorize=False)
        kind, link = x
        try:
            try:
                raise ValueError('inner')
            except ValueError as inner:
                exc = (FalsyError if kind else RuntimeError)('outer')
                if link == 'cause': raise exc from inner
                if link == 'context': raise exc
                raise exc from None
        except Exception:
            logger.exception('report')
        return ['ValueError: inner' in out.getvalue(), 'outer' in out.getvalue(),
                'direct cause' in out.getvalue(), 'During handling' in out.getvalue()]
    if repo == 'isort':
        import hashlib
        dep=Path(__file__).resolve().parents[3]/'artifacts/transfer40/deps/mypy_extensions.py'
        if hashlib.sha256(dep.read_bytes()).hexdigest()!='198ee22e5da53ea6cb0fdd0f4e6d94fd2c40e0c6afbf0bf3a4cf0c112620a919':
            raise ValueError('Dependency drift')
        sys.path.insert(0,str(dep.parent))
        import isort
        return isort.code(x)
    if repo == 'simplejson':
        import simplejson
        class Key(dict):
            def __call__(self, pair): return -pair[1]
            def __bool__(self):
                if x[0]=='raise': raise AssertionError
                return x[0]=='true'
        return simplejson.JSONEncoder(item_sort_key=None if x[0]=='none' else Key(),
                                      sort_keys=x[1]).encode(dict(a=1,b=2))
    if repo == 'mistune':
        from mistune.toc import render_toc_ul
        data = [(level,str(i),'heading') for i,level in enumerate(x[1])]
        return render_toc_ul(iter(data) if x[0] else data)
    if repo == 'backoff':
        from backoff import constant
        return list(itertools.islice(constant(x), 4))
    if repo == 'tomli-w':
        from tomli_w import dumps
        return dumps({'a':{'b':2}}, indent=x)
    if repo == 'parse':
        from parse import parse
        return parse('{:d}',x)[0]
    if repo == 'pycparser':
        from pycparser import c_ast,c_generator
        return c_generator.CGenerator().visit(getattr(c_ast,x[0])(x[2] if len(x)>2 else 'A',x[1]))
    if repo == 'schema':
        from schema import Schema,Optional
        return Schema({Optional("x",default=x):type(x)}).json_schema("fixture")["properties"]["x"]
    if repo == 'lark':
        from lark import Tree
        from lark.tree_templates import Template
        tpl=Template(Tree(x[0],[]))
        tree=Tree(x[1],[Tree(x[0],[])] if x[1]=='root' else [])
        return [[subtree.data, result] for subtree,result in tpl.search(tree)]
    if repo == 'petl':
        import types
        version=types.ModuleType("petl.version")
        version.version="0.0.0"
        sys.modules["petl.version"]=version
        import petl
        data=[('key','value'),('a',2),('a',3),('b',4)]
        return list(petl.distinct(data,key='key',count=x[0],presorted=x[1]))
    raise KeyError(repo)

out=[]
for arg in json.load(sys.stdin):
    with contextlib.redirect_stdout(io.StringIO()):
        try: result=call(arg)
        except (ImportError,ModuleNotFoundError): raise
        except Exception as exc: result='!'+type(exc).__name__
    out.append(result)
print(json.dumps(out,allow_nan=False))
