"""Single-function runner. No model client, references or repository checkout in this process."""
import resource,sys,signal,json,contextlib,io,ast,datetime,calendar,re,math,decimal,string
from decimal import Decimal
from calendar import isleap
from math import trunc, floor
from types import SimpleNamespace
import __future__
resource.setrlimit(resource.RLIMIT_CPU,(2,3))
def alarm(*a):raise TimeoutError
signal.signal(signal.SIGALRM,alarm)
def decode(x):
    if isinstance(x,dict):
        if '$dt' in x:return datetime.datetime.fromisoformat(x['$dt'])
        if '$decimal' in x:return Decimal(x['$decimal'])
        if '$set' in x:return set(x['$set'])
        if '$column' in x:return SimpleNamespace(datatype={'set':set,'int':int,'str':str,'Decimal':Decimal}[x['$column']])
    return x
def output(x):
    if isinstance(x,set):return {'$set':sorted(x)}
    if isinstance(x,Decimal):return {'$decimal':str(x)}
    if isinstance(x,SimpleNamespace):return vars(x)
    if isinstance(x,(datetime.date,datetime.datetime)):return x.isoformat()
    raise TypeError
def probe(code,args):
    env={k:globals()[k] for k in ('datetime','calendar','re','math','decimal','string','Decimal','trunc','floor','isleap')}
    env.update(week_day=lambda y,m,d:datetime.date(y,m,d).isoweekday(),
               days_in_year=lambda y:365+isleap(y),is_leap=isleap,
               ParserError=type("ParserError",(ValueError,),{}),
               CountryDoesNotExist=type("CountryDoesNotExist",(Exception,),{}),
               CURRENCIES={k:SimpleNamespace(country_codes=[k]) for k in ("US","GB")})
    tree=ast.parse(code)
    func,=tree.body
    assert isinstance(func,ast.FunctionDef) and not func.decorator_list
    exec(compile(tree,'candidate','exec',flags=__future__.annotations.compiler_flag),env)
    answers=[]
    for a in args:
        signal.setitimer(signal.ITIMER_REAL,.2)
        try:
            try:r={'value':env[func.name](*a)}
            except (NameError,TimeoutError,ImportError,MemoryError):raise
            except Exception as e:r={'error':type(e).__name__}
            text=json.dumps(r,default=output,allow_nan=False)
            assert len(text)<4096
            answers.append(json.loads(text))
        finally:signal.setitimer(signal.ITIMER_REAL,0)
    return answers
with contextlib.redirect_stdout(io.StringIO()):
    result=probe(**json.load(sys.stdin,object_hook=decode))
print(json.dumps(result))
