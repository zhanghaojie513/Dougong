import sys,runpy,json,contextlib,io
from pathlib import Path
file,api=sys.argv[1:]
sys.path.insert(0,str(Path(file).parts[0]))
args=json.load(sys.stdin)
if file.startswith('more-itertools/') and 'from six' in Path(file).read_text():
 import hashlib
 compat=Path(__file__).resolve().parents[3]/'artifacts/upstream/deps33'
 if hashlib.sha256((compat/'six.py').read_bytes()).hexdigest()!='c51c91f703d3d4b3696c923cb5fec213e05e75d9215393befac7f2fa6a3904df':
  raise ValueError('Unexpected six version')
 sys.path.append(str(compat))
class ComparableItem:
 def __init__(self,n,i):self.n,self.i=n,i
 def __lt__(self,other):return self.n<other.n
 def __gt__(self,other):raise TypeError()
class BoundedList(list):
 writes=0
 def __setitem__(self,index,value):
  self.writes+=1
  if self.writes>1000:raise RuntimeError("swap budget")
  super().__setitem__(index,value)
if file.startswith('toolz/'):
 # Load only the modules used by the target, without triggering unrelated package imports.
 import types
 package=types.ModuleType('toolz')
 package.__path__=[str(Path('toolz/toolz').resolve())]
 sys.modules['toolz']=package
class MeasuredList(list):
 def __len__(self):return super().__len__()+self.offset
with contextlib.redirect_stdout(io.StringIO()):
 if file.startswith(('wcwidth/','python-semver/','networkx/')):
  sys.path.insert(0,str(Path(__file__).resolve().parent))
  from fixture37 import load,version_case
  fn=load(file,api)
 elif file.startswith(('cachetools/','funcy/','mpmath/')):
  import importlib,types
  if file.startswith('mpmath/'):
   version=types.ModuleType('mpmath._version')
   version.__version__='0.0.dev0'
   sys.modules[version.__name__]=version
   import importlib.metadata
   original_version=importlib.metadata.version
   importlib.metadata.version=lambda name:version.__version__ if name=="mpmath" else original_version(name)
   import mpmath
   if api in ('_airy_zero','_hurwitz'):
    fn=getattr(importlib.import_module('.'.join(Path(file).with_suffix('').parts[1:])),api)
   else:fn=mpmath.matrix if api=='_matrix' else getattr(mpmath,api)
  elif file.startswith('cachetools/'):
   sys.path.insert(0,'cachetools/src')
   import cachetools
   fn=getattr(cachetools,api)
  else:
   fn=getattr(importlib.import_module('.'.join(Path(file).with_suffix('').parts[1:])),api)
 elif file.startswith('pydash/'):
  import hashlib,importlib
  deps=Path(__file__).resolve().parents[3]/'artifacts/upstream/deps29'
  if hashlib.sha256((deps/'typing_extensions.py').read_bytes()).hexdigest()!='433d11d170d3a24d2eb065ebc1bfe848cea7e3d7ce68567ab52bea2d4c2f7ed8':
   raise ValueError('Unexpected typing_extensions version')
  sys.path[:0]=[str(deps),'pydash/src']
  fn=getattr(importlib.import_module('pydash.'+Path(file).stem),api)
 elif file.startswith(('stdnum/','string-utils/','w3lib/')):
  import importlib
  fn=getattr(importlib.import_module('.'.join(Path(file).with_suffix('').parts[1:])),api)
 elif file.startswith('humanize/'):
  # A source checkout has no generated _version module. Load the
  # original submodules directly, without running package metadata code.
  import importlib,types
  package=types.ModuleType('humanize')
  package.__path__=[str(Path('humanize/src/humanize').resolve())]
  sys.modules['humanize']=package
  fn=getattr(importlib.import_module('humanize.'+Path(file).stem),api)
 elif file.endswith('more_itertools/recipes.py'):
  import more_itertools.recipes as module
  fn=getattr(module,api)
 elif file.endswith('more_itertools/more.py'):
  import more_itertools.more as module
  fn=getattr(module,api)
 elif file.endswith('lamberts_ellipsoidal_distance.py'):
  from geodesy.lamberts_ellipsoidal_distance import lamberts_ellipsoidal_distance as fn
 elif file.endswith('/maths/abs_min.py'):
  import maths.abs_min as module
  fn=getattr(module,api)
 else:fn=runpy.run_path(file)[api]
 out=[]
 for a in args:
  try:
   if api=='merge_with' and file.startswith('toolz/'):
    from collections import UserDict
    a=[sum,*([UserDict(a[0])] if a[1] else a[0])]
   if api=='tree_sort' and len(a)==2:
    a=[iter(a[0]) if a[1] else a[0]]
   if api=='accumulate':a.insert(0,lambda x,y:x+y)
   if api=='partition_all' and len(a)==3:
    a[1]=MeasuredList(a[1])
    a[1].offset=a.pop()
   if api=='reduceby':a=[a[0],lambda total,x:total+x['cost'],a[1],0]
   if api=='cyclic_sort':a[0]=BoundedList(a[0])
   if file.startswith('networkx/') and api in ('dag_longest_path','scale_free_graph','weisfeiler_lehman_graph_hash'):
    import networkx as nx
    if api=='dag_longest_path':v=fn(nx.path_graph(a[0],create_using=nx.DiGraph()))
    elif api=='scale_free_graph':v=len(fn(a[0],delta_in=a[1],delta_out=a[2],seed=42))
    else:
     graph=nx.path_graph(4)
     nx.set_node_attributes(graph,'a','label')
     v=fn(graph,node_attr='label',iterations=a[0])
   elif file.startswith('python-semver/'):v=version_case(fn,a)
   elif file.startswith('wcwidth/') and api=='clip':v=fn(*a,tabsize=0)
   elif api=='_airy_zero':v=float(fn(mpmath.mp,0,a[0],0))
   elif api=='_hurwitz':v=float(fn(mpmath.mp,mpmath.mpf(a[0]),a[1]))
   elif api=='empty' and file.startswith('funcy/'):
    result=fn(a[0].encode() if a[1]=='bytes' else a[0])
    v=[type(result).__name__,len(result)]
   elif api=='Cache':
    if len(a)==1:v=fn(*a).maxsize
    else:
     cache=fn(a[0],getsizeof=int)
     cache['item']=a[1]
     v=cache.currsize
   elif api=='chebyfit':v=list(map(float,fn(lambda x:x*x,[-1,1],a[0])))
   elif api=='_matrix':
    matrix=fn(*a)
    v=[matrix.rows,matrix.cols]
   elif api=='asyn_fluidc':
    import networkx as nx
    v=sorted(sorted(c) for c in fn(nx.path_graph(5),1,max_iter=a[0],seed=1))
   elif api=='circular_ladder_graph':v=sorted(fn(*a).edges())
   elif api=='_cut_iter':v=[list(x) for x in fn(*a[:-1],iter(a[-1]))]
   elif api=='join' and file.startswith('funcy/'):v=fn([s.encode() for s in a[0]]).decode() if a[1] else fn(a[0])
   elif api=='is_match':v=fn(*map(set,a))
   elif api=='is_equal':
    left,right=[a[0]],[a[1]]
    if a[2]:
     left.append(left)
     right.append(right)
    v=fn(left,right)
   elif api=='is_nan':
    import decimal
    v=fn(decimal.Decimal(a[0]) if a[1] else float(a[0]))
   elif api=='truncate':
    import re
    v=fn(a[0],a[1],separator=re.compile(a[2]))
   elif file.startswith('pydash/'):v=fn(*a)
   elif api=='getter' and file.startswith('toolz/'):v=fn(a[0])(a[1])
   elif api=='unzip' and file.startswith('toolz/'):v=[list(x) for x in fn(*a)]
   elif api=='natural_list' and len(a)==2:
    v=fn(iter(a[0]) if a[1] else a[0])
   elif api=='random_product':v=fn(a[0],repeat=a[1])
   elif api=='prime_sieve_eratosthenes':
    with contextlib.redirect_stdout(io.StringIO()) as printed:
     result=fn(*a)
    v=result if result is not None else [int(x) for x in printed.getvalue().split(',') if x.strip()]
   elif api=='namedtuple' and len(a)==4:v=list(fn(a[0],a[1])(*a[2:]))
   elif api=='namedlist':v=list(fn('Record',a[0])._fields)
   elif api=='SpooledStringIO':
    obj=fn()
    obj.write('abcdef')
    obj.seek(*a)
    v=obj.tell()
   elif api=='MultiFileReader':v=fn(io.StringIO(a[0]),io.StringIO(a[1])).read(a[2])
   elif api=='parse_timedelta':v=fn(*a).total_seconds()
   elif api=='Bits' and len(a)==3 and a[2]=='len':
    obj=fn(a[0],a[1])
    v=[obj.val,obj.len]
   elif api=='Bits':v=fn(*a).as_list()
   elif api=='html_to_unicode':v=fn(None,a[0].encode('ascii'))[0]
   elif api=='IndexedSet':
    obj=fn(a[0])
    v=obj.pop(a[1]) if a[2] else obj[a[1]]
   elif api=='ParsedException':v=fn.from_string(a[0]).exc_type
   elif api=='OneToOne':
    obj=fn()
    obj.update(a[0])
    v=dict(obj)
   elif api=='numeric_range':
    if a[0]=='slice':v=list(fn(5)[slice(*a[1:])])
    elif a[0]=='rev':v=list(reversed(fn(*a[1:])))
    elif a[0]=='member':
     obj=fn(*a[1:])
     v=[[x in obj,obj.index(x)] for x in obj]
    else:
     left,right=map(lambda args:fn(*args),a[1:])
     v=[left==right,hash(left)==hash(right)]
   elif api=='seekable':
    obj=fn([1,2],maxlen=a[0])
    v=[obj.peek() if a[1] else bool(obj),next(obj)]
   elif api=='zip_broadcast' and len(a)==1 and isinstance(a[0],bool):
    class Single:
     seen=False
     def __iter__(self):
      if self.seen:raise ValueError('consumed twice')
      self.seen=True
      return iter([1,2])
    v=list(fn(Single() if a[0] else [1,2],3))
   elif api=='iter_index' and len(a)==5:
    v=list(fn(iter(a[0]) if a[4] else a[0],*a[1:4]))
   elif api=='_chunked_even_finite':
    v=list(fn(range(a[0]) if not a[2] else dict.fromkeys(range(a[0])),a[0],a[1]))
   elif api=='chunked':
    try:v=list(fn(*a))
    except ValueError as e:v=['ValueError','n must be at least 0' in str(e)]
   elif api=='peekable':
    it=iter(range(10))
    v=[fn(it)[slice(*a)],next(it,None)]
   elif api=='last':
    class Forward:
     __reversed__=None
     def __iter__(self):return iter(a[0])
    v=fn(Forward() if a[1] else a[0],None)
   elif api=='sample':v=sorted(fn([1,2],a[1],counts=a[0],strict=True))
   elif api=='distinct_permutations':v=sorted(map(repr,fn(a[0])))
   elif api=='repeat_each':
    from itertools import islice
    def limited():
     yield from range(5)
     raise RuntimeError('too far')
    v=list(islice(fn(limited() if a[0] else [1,2],a[1]),4))
   elif api=='chunked_even' and len(a)==3:
    def bounded():
     for i,x in enumerate(a[0]):
      if i>a[1]**2:raise RuntimeError('too far')
      yield x
    v=next(iter(fn(bounded(),a[1])))
   elif api=='zip_broadcast' and len(a)==2:v=list(fn(*a,strict=True))
   elif api=='ichunked':v=[list(chunk) for chunk in fn(*a)]
   elif api=='iterate':
    from itertools import islice
    def inc(n):
     if n>=4:raise StopIteration()
     return n+1
    v=list(islice(fn(inc,0),a[0]))
   elif api=='nth_product':v=fn(0,iter(a[0]),repeat=a[1])
   elif api=='partial_product' and len(a)==3 and type(a[2]) is bool:v=list(fn(iter(a[0]) if a[2] else a[0],repeat=a[1]))
   elif api=='split_after':v=list(fn(a[0],lambda x:x==1,a[1]))
   elif api=='value_chain':
    def broken():
     yield 1
     raise TypeError('iteration failed')
    v=[x if isinstance(x,int) else type(x).__name__ for x in fn(broken() if a[0]=="bad" else a[0])]
   elif api=='locate':v=list(fn(a[0],lambda *xs:len(xs)==1,window_size=a[1]))
   elif api=='_windowed_running_mean':v=list(fn(iter(a[0]),a[1]))
   elif api=='running_mean':
    class Size:
     def __index__(self):return 2
    v=list(fn(a[0],maxlen=Size() if a[1]=='index' else a[1]))
   elif api=='bucket' and len(a)==1:
    groups=fn([10,11,20],lambda n:n//10)
    if a[0]=='missing':list(groups[3])
    if a[0]=='membership':3 in groups
    v=sorted(groups)
   elif api in ('bucket','all_unique'):
    class Key:
     def __bool__(self):return False
     def __call__(self,x):return x%2
    if api=='bucket':v=list(fn(a[0],lambda x:x,validator=Key() if a[1] else None)[2])
    else:v=fn(a[0],Key() if a[1] else None)
   elif api=='split_before':v=list(fn(a[0],lambda x:x==1))
   elif api=='one':
    class Invalid(Exception):
     def __bool__(self):return False
    v=fn(a[0],Invalid(),Invalid())
   elif api=='replace':v=list(fn(a[0],lambda *xs:sum(x==1 for x in xs)>0,[3],window_size=a[1]))
   elif api=='product_index':v=fn(iter(a[0]) if a[1] else a[0],[1,2],[3,4])
   elif api=='CoordinateCompressor':
    obj=fn([10,20,30])
    v=(obj.decompress if a[0] else obj.compress)(a[1])
   elif api=='MaxFenwickTree' and a[0]=='coverage':
    size=a[1]
    v=True
    for pos in range(size):
     tree=fn(size)
     tree.update(pos,9)
     for j in range(size):
      if j!=pos:tree.update(j,1)
     if any(tree.query(i,j)!= (9 if i<=pos<j else 1) for i in range(size) for j in range(i+1,size+1)):
      v=False
      break
     tree.update(pos,0)
     if tree.query(0,size)!=1:v=False;break
   elif api=='MaxFenwickTree' and a[0]=='reads':
    size=a[1]
    class Visits(list):
     reads=0
     def __getitem__(self,key):
      Visits.reads+=len(range(*key.indices(len(self)))) if isinstance(key,slice) else 1
      return super().__getitem__(key)
     def __iter__(self):
      for i in range(len(self)):yield self[i]
    tree=fn(size)
    tree.arr,tree.tree=Visits(tree.arr),Visits(tree.tree)
    tree.update(0,20)
    tree.update(0,3)
    v=tree.query(0,size)==3 and Visits.reads <= 4*size.bit_length()**2
   elif api=='MaxFenwickTree':
    tree=fn(8)
    for i,n in a[0]:tree.update(i,n)
    v=tree.query(*a[1:])
   elif api=='sum_of_digits_recursion':
    def unavailable(*a):raise AssertionError('iterative helper was called')
    fn.__globals__['sum_of_digits']=unavailable
    v=fn(*a)
   elif api=='make_linked_list':v=str(fn(iter(a[0]) if a[1] else a[0]))
   elif api=='Ellipse':v=round(fn(*a).perimeter,9)
   elif api=='Matrix':
    rows,cols=len(a[0]),len(a[0][0])
    m=fn(rows,cols,a[0])
    safe=m.is_safe(0,0,[[False]*cols for _ in range(rows)])
    v=[type(safe).__name__,safe,m.count_islands()]
   elif api in ('comp_and_swap','insert_next','smoothsort','shell_sort'):
    items=[ComparableItem(n,i) for i,n in enumerate(a[0])]
    if api=='comp_and_swap':fn(items,0,1,a[1])
    elif api=='insert_next':fn(items,1)
    else:items=fn(items)
    v=[x.n for x in items] if api in ('smoothsort','shell_sort') else [[x.n,x.i] for x in items]
   elif api.startswith('bubble_sort_'):
    v=[[x.n,x.i] for x in fn([ComparableItem(n,i) for i,n in enumerate(a[0])])]
   elif api=='PrefixSum':v=fn(a[0]).get_sum(*a[1:])
   elif api=='SegmentTree':
    # This revision's public driver supplies its input as a module global.
    fn.build.__globals__['A']=a[0]
    v=fn(a[0]).N
   elif api=='calculation_span':
    v=[0]*len(a[0])
    fn(a[0],v)
   elif api=='topological_sort' and len(a)==1:
    v=fn({int(k):values for k,values in a[0].items()})
   elif api=='first' and len(a)==2:
    try:v=fn(*a) if a[1] else fn(a[0])
    except ValueError as e:v=[type(e).__name__,type(e.__cause__).__name__]
   elif api=='heap_sort' and len(a)==2:
    items=[ComparableItem(n,i) for i,n in enumerate(a[0])]
    v=[x.n for x in fn(items)]
   elif api in ('adaptive_merge_sort','merge_sort','stooge_sort'):
    v=[[x.n,x.i] for x in fn([ComparableItem(n,i) for i,n in enumerate(a[0])])]
   elif api=='BinaryHeap':
    heap=fn()
    for x in a[0]:heap.insert(x)
    v=[heap.remove_min() for _ in a[0]]
   else:v=fn(*a)
   if hasattr(v,'__next__'):v=list(v)
   if hasattr(v,"a_coeffs"):v=v.a_coeffs+v.b_coeffs
   if api in ('intro_sort','heap_sort') and len(a)==1:v=[v,v is a[0]]
   if api in ('is_sorted','pigeonhole_sort','flash_sort'):v=[v,a[0]]
   out.append(v)
  except Exception as ex:out.append(str(ex) if api=='perfect' else ['!'+type(ex).__name__,a[0]] if api=='cyclic_sort' else '!'+type(ex).__name__)
print(json.dumps(out))
