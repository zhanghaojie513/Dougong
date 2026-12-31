import io, json, sys, contextlib, collections.abc, types
from pathlib import Path
repo,=sys.argv[1:]
deps=Path(__file__).resolve().parents[3]/'artifacts/transfer41/deps'
sys.path[:0]=[str(Path.cwd()/'src'), str(Path.cwd()),str(deps)]
def call(x):
    if repo=='icecream':
        from icecream.icecream import prefix_first_line_indent_remaining
        return prefix_first_line_indent_remaining('>>',x)
    if repo=='mccabe':
        from mccabe import McCabeChecker
        McCabeChecker.parse_options(types.SimpleNamespace(max_complexity=x))
        return McCabeChecker.max_complexity
    if repo=='mercantile':
        from mercantile import simplify
        return sorted(simplify([tuple(t) for t in x]))
    if repo=='bottle':
        from bottle import _parse_http_header
        return _parse_http_header(x)
    if repo=='markupsafe':
        from markupsafe import escape
        class Proxy:
            __class__=str
            def __html__(self): return '<html'+str(x)+'>'
        return escape(Proxy() if x in (1,2) else '<'+str(x))
    if repo=='django-environ':
        from environ import Env
        return Env.parse_value(x,dict(value=str,cast={'a':int}))
    if repo=='geopy':
        from geopy.geocoders.base import Geocoder
        return Geocoder._coerce_point_to_string(None,tuple(x))
    if repo=='requests':
        from requests.utils import guess_filename
        return repr(guess_filename(types.SimpleNamespace(name=x[1].encode() if x[0] else x[1])))
    if repo=='xlrd':
        from xlrd.xlsx import cell_name_to_rowx_colx
        return cell_name_to_rowx_colx(x)
    if repo=='marshmallow':
        from marshmallow.utils import from_timestamp_ms
        return from_timestamp_ms(x).isoformat()
    if repo=='toml':
        import toml
        return str(toml.loads(x))
    if repo=='referencing':
        from referencing import Resource, Registry
        return Resource.opaque(contents={'foo':'v','bar':{'a':4},'x':2}).pointer(x,resolver=Registry().resolver()).contents
    if repo=='jinja':
        from jinja2.filters import do_int
        return do_int(x,17)
    if repo=='tomlkit':
        from tomlkit._utils import escape_string
        class Custom(str):
            def __str__(self): return 'overridden'
        return escape_string(Custom(x[1]) if x[0] else x[1])
    if repo=='dicttoxml':
        collections.Iterable=collections.abc.Iterable
        from dicttoxml import convert_list
        return convert_list([{'a':1}] if x[0] else [x[1]],False,'root',bool(x[1]),lambda _: 'part',False)
    if repo=='yarl':
        from yarl import URL
        a,b=map(URL,x)
        return [a<b,a<=b,a==b,a>=b,a>b]
    raise KeyError(repo)
out=[]
for arg in json.load(sys.stdin):
    with contextlib.redirect_stdout(io.StringIO()):
        try: result=call(arg)
        except (ImportError,ModuleNotFoundError): raise
        except Exception as exc: result='!'+type(exc).__name__
    out.append(result)
print(json.dumps(out,allow_nan=False))
