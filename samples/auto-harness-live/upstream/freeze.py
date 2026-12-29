import json,sys,shutil,subprocess,tempfile,re
from pathlib import Path
from cases import cases,train
from verify import here,digest,score,bitmap
root=Path('artifacts/upstream').resolve()
def git(r,*args):return subprocess.check_output(['git','-C',r,*args],text=True).strip()
def group(repo,rev,api,args,after_api=None,public_api=None):
 r=root/repo
 fix=git(r,'rev-parse',rev)
 base=git(r,'rev-parse',rev+'^')
 files=git(r,'diff','--diff-filter=M','--name-only',base,fix).splitlines()
 if repo=="underscore":files=[x for x in files if x.startswith("modules/")]
 paths=[x for x in files if x.endswith(('.py','.js')) and 'test' not in x.lower() and re.search(r'\b(?:var|const|function|def|class) '+api+r'\b',git(r,'show',base+':'+x))]
 if len(paths)>1:paths=[x for x in paths if ('recursion' in x)==(len(args[0])>1)]
 if not paths:paths=[x for x in files if x.endswith('/_'+api+'.js')]
 path,=paths
 g=dict(repo=repo,fix=fix,base=base,api=api,args=args,path=repo+'/'+path,node=str(Path(shutil.which('node')).resolve()))
 if public_api is not None:
  if after_api:raise ValueError('Public entry must be stable across revisions')
  g['public_api']=public_api
 for commit,label in [(base,'before'),(fix,'after')]:
  with tempfile.TemporaryDirectory() as tmp:
   folder=Path(tmp).resolve()
   for name in [path]+(["more_itertools/recipes.py","more_itertools/more.py","more_itertools/__init__.py"] if repo=="more-itertools" else [])+(["maths/abs.py"] if path=="maths/abs_min.py" else [])+(["geodesy/haversine_distance.py"] if "lamberts" in path else [])+(["audio_filters/iir_filter.py"] if "butterworth" in path else [])+(['maths/greatest_common_divisor.py'] if 'least_common_multiple' in path or path=='maths/carmichael_number.py' else []):
    file=folder/repo/name;file.parent.mkdir(exist_ok=True,parents=True)
    file.write_bytes(subprocess.check_output(['git','-C',r,'show',commit+':'+name]))
   if repo in ('cachetools','networkx','funcy','mpmath','wcwidth','python-semver','croniter','pyparsing','pypdf','boltons','python-qrcode','faker') and '/' in path:
    from io import BytesIO
    import tarfile
    package={'croniter':'src/croniter','cachetools':'src/cachetools','python-semver':'src/semver','python-qrcode':'qrcode'}.get(repo,repo)
    tree=subprocess.check_output(['git','-C',r,'archive',commit,package])
    with tarfile.open(fileobj=BytesIO(tree)) as archive:archive.extractall(folder/repo,filter='data')
   if repo in ('dates','ramda','underscore','toolz','humanize','stdnum','string-utils','pydash','w3lib'):
    from io import BytesIO
    import tarfile
    tree=subprocess.check_output(['git','-C',r,'archive',commit,{'dates':'src','ramda':'source','underscore':'modules','toolz':'toolz','humanize':'src/humanize','stdnum':'stdnum','string-utils':'string_utils','pydash':'src/pydash','w3lib':'w3lib'}[repo]])
    with tarfile.open(fileobj=BytesIO(tree)) as archive:archive.extractall(folder/repo,filter='data')
   if label=='after' and after_api:
    g['after_api']=after_api
    g[label]=score(folder,dict(g,api=after_api))
    continue
   if label=='after' and api=='kmp' and not public_api:
    g[label]=score(folder,dict(g,api='knuth_morris_pratt',args=[a[::-1] for a in args]))
    continue
   g[label]=score(folder,dict(g,api='abs_min') if label=='after' and api=='absMin' else g)
 g['bits']=bitmap(g['before'],g['after'])
 return g
def inspect():
 for message,*parts in train+cases:
  for p in parts:
   try:
    g=group(*p)
    print(g['api'],g['bits'],str(g['after'])[:110])
   except Exception as e:print(p[2],str(e)[:300])
def snapshot(folder,groups):
 # Independent synthetic root whose subtrees are exactly the original upstream trees.
 folder.mkdir()
 git(folder,'init','-q')
 for repo,base in sorted({(g['repo'],g['base']) for g in groups}):
  git(folder,'fetch','-q','--depth=1',str(root/repo),base)
  git(folder,'read-tree','--prefix='+repo+'/',base)
 tree=git(folder,'write-tree')
 commit=git(folder,'-c','user.name=Fixture','-c','user.email=fixture@localhost','commit-tree',tree,'-m','Pinned source trees')
 git(folder,'update-ref','HEAD',commit)
 for g in groups:
  assert git(folder,'rev-parse',commit+':'+g['repo'])==git(root/g['repo'],'rev-parse',g['base']+'^{tree}')
 return commit
def freeze(d):
 # A synthetic commit timestamp must never be the only difference
 # between two tasks. Check parent trees before creating any snapshots.
 identities=set()
 for _,*parts in cases:
  trees=tuple(sorted({(repo,git(root/repo,'rev-parse',rev+'~1^{tree}')) for repo,rev,*_ in parts}))
  if trees in identities:raise ValueError('Two tasks have the same source trees')
  identities.add(trees)
 d.mkdir()
 experience=[];truth={};tasks=[];training=[]
 for summary,p in train:
  g=group(*p)
  assert any(g['bits']) and not all(g['bits'])
  training.append(g)
  g['context']=2
  diff=git(root/g['repo'],'diff','-U2',g['base'],g['fix'],'--',g['path'].split('/',1)[1])
  experience.append(dict(Commit=g['fix'],Summary=summary,Change=diff,Before=g['bits'],After=[True]*len(g['bits'])))
 for i,(problem,*parts) in enumerate(cases,1):
  key='issue-'+str(i)
  groups=[group(*p) for p in parts]
  for g in groups:
   assert any(g['bits']) and not all(g['bits']),g['api']
   assert not re.search(r'\b'+re.escape(g['api'])+r'\b',problem,re.I) and g['path'] not in problem
  folder=d/key
  base=snapshot(folder,groups)
  before=sum([g['bits'] for g in groups],[])
  assert any(before)
  truth[key]=dict(before=before,groups=groups)
  check=dict(Name='behavior',Executable=str(Path(sys.executable).resolve()),Arguments=['-IB',str(here/'verify.py'),digest(),str(d/'reference.json'),key],BaselineExpectedExitCode=10)
  tasks.append(dict(Id=key,Problem=problem,Upstream=True,SymptomOnly=True,Locations={},Plan=dict(Repository=str(folder),BaseCommit=base,AllowedFiles=[],Checks=[check])))
  print(key,base,flush=True)
 for k,v in [('batch',dict(Tasks=tasks,Experience=experience)),('training',training),('reference',truth)]:
  (d/(k+'.json')).write_text(json.dumps(v,indent=2))
if __name__=='__main__':freeze(root/sys.argv[1])
