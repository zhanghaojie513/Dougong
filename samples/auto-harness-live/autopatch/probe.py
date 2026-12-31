"""Isolated function-level differential checks. No other checkout or answer key in process."""
import resource
resource.setrlimit(resource.RLIMIT_CPU,(3,4))
import ast,contextlib,io,json,sys,math,re,string,unicodedata,itertools,functools,collections,datetime,decimal,textwrap,operator,statistics,typing,random,signal
def timeout(*a):raise TimeoutError
signal.signal(signal.SIGALRM,timeout)
def evaluate(data):
    src,name,xs,path=data
    tree=ast.parse(src)
    defs=[]
    for node in tree.body:
        if isinstance(node,ast.FunctionDef) and not node.decorator_list:
            if all(isinstance(v,ast.Constant) for v in node.args.defaults+list(filter(None,node.args.kw_defaults))):
                defs.append(node)
        if isinstance(node,ast.Assign) and all(isinstance(t,ast.Name) for t in node.targets):
            try:ast.literal_eval(node.value)
            except Exception:continue
            defs.append(node)
    env={m.__name__:m for m in (math,re,string,unicodedata,itertools,functools,collections,datetime,decimal,textwrap,operator,statistics,typing)}
    tree.body=defs
    exec(compile('from __future__ import annotations\n','<init>','exec'),env)
    import __future__
    exec(compile(tree,path,'exec',flags=__future__.annotations.compiler_flag),env)
    func=env[name]
    seen=collections.defaultdict(set)
    def trace(frame,event,arg):
        if event=='line':seen[frame.f_code.co_filename].add(frame.f_lineno)
        return trace
    result=[]
    for args in xs:
        seen.clear()
        signal.setitimer(signal.ITIMER_REAL,.03)
        try:
            sys.settrace(trace)
            try:v=func(*args)
            finally:sys.settrace(None)
            if isinstance(v,bytes):v={'bytes':v.hex()}
            if not isinstance(v,(str,float,bool,int,list,tuple,dict,type(None))):raise TypeError()
            raw=json.dumps(v,sort_keys=True,allow_nan=False)
            item=['value',v] if len(raw)<600 else None
        except (ValueError,IndexError,KeyError,ZeroDivisionError,OverflowError,AssertionError) as e:item=['error',type(e).__name__]
        except BaseException:item=None
        finally:
            signal.setitimer(signal.ITIMER_REAL,0)
            sys.settrace(None)
        result.append([item,{file:sorted(lines) for file,lines in seen.items()}])
    return result

answers=[]
for d in json.load(sys.stdin):
    with contextlib.redirect_stdout(io.StringIO()):
        try:answers.append(evaluate(d))
        except BaseException:answers.append(None)
print(json.dumps(answers,allow_nan=False))
