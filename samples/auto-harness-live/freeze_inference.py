"""Freeze fresh adaptations and a redacted, foreground-only development history."""
import hashlib
import json
from pathlib import Path
import sys
import subprocess
import tarfile

out,archives,previous=map(Path,sys.argv[1:])
out.mkdir(exist_ok=False,parents=True)
def read(p): return json.loads(p.read_bytes())
def sha(x): return hashlib.sha256(x if isinstance(x,bytes) else x.encode()).hexdigest().upper()
meta=read(previous/'freeze.json')
if sha((previous/'manifest.json').read_bytes())!=meta['digest']: raise ValueError('old manifest drift')
root,=(previous/'.dougong-desktop/auto-harness/service').glob('*/contract.json')
subprocess.run(['dotnet','run','--project',str(Path(__file__).resolve().parent),'-c','Release','--no-build','--',
                'project-history',str(previous/'manifest.json'),str(root.parent),str(out/'history.json')],check=True)
if not read(out/'history.json'): raise ValueError('no foreground failure')
packages={}
for name,(_,expected) in meta['packages'].items():
    path=archives/('dgb-'+name+'.tgz')
    if sha(path.read_bytes())!=expected.upper(): raise ValueError(name)
    packages[name]=tarfile.open(path)
    (out/(name+'-LICENSE.txt')).write_bytes((previous/(name+'-LICENSE.txt')).read_bytes())
projects=[]
sources={}
def add(task,pkg,path,fn,setup,goal,inputs,first,second,downstream,adapter):
    raw=packages[pkg].extractfile('package/'+path+'.js').read().decode()
    if pkg=='d3-array': code=raw.replace('export default ','')
    else:
        body=raw.split('*/')[-1].split('function ',1)[1].split('{',1)[1].rsplit('}',1)[0]
        code='function '+fn+'(input){'+setup+body+'}'
    a,b=fn+'.js',second+'.js'
    example=[]; tests=[]; seen={}
    for i,x in enumerate(inputs):
        y=first(x); z=adapter(y)
        for probe in [dict(Module=a,Input=x,Expected=y),dict(Module=b,Input=y,Expected=z),dict(Module=b,Via=[a],Input=x,Expected=z)]:
            key=(probe['Module'],str(probe.get('Via')),json.dumps(probe['Input']))
            if key in seen:
                if seen[key]!=probe['Expected']: raise ValueError(task)
                continue
            seen[key]=probe['Expected']
            (example if i<2 else tests).append(probe)
    sources[task]=pkg+'/'+path
    projects.append(dict(Id=task,Requirement=fn+' '+goal+' '+second+' accepts that result directly and '+downstream+' Change both modules.',
        Files={a:code,b:'function '+second+'(input){throw Error("unfinished");}'},Examples=example,Tests=tests))

def text(task,fn,setup,goal,first,second,desc,adapter,lib='ramda'):
    add(task,lib,('es/' if lib=='ramda' else '_')+fn,fn,setup,
        'takes a string of Unicode code points. '+goal,['abc!a','zbc!z','','😺!','𐐷xy🦉!','á😀','!🌵!!','🧪🧪xy','ab'],first,second,desc,adapter)

# Holdout and development use distinct source functions.
text('filter-log','arrayFilter',"var array=input,predicate=x=>x!=='!';",'Return an array excluding !.',lambda s:list(s.replace('!','')),'combine','joins with dots.','.'.join,'lodash')
text('checkpoints','scan',"var list=input,acc='',fn=(a,b)=>a+b;",'Return the array of all prefixes including the empty prefix.',lambda s:[s[:i] for i in range(len(s)+1)],'depth','returns array length minus one.',lambda a:len(a)-1)
text('insert-flag','insert',"var list=input,idx=1,elt='*';",'Return an array inserting * at index 1 or end if shorter.',lambda s:list(s[:1]+'*'+s[1:]),'banner','joins without separator.',''.join)
text('delete-token','remove','var list=input,start=1,count=1;','Return an array removing the element at index 1 if present.',lambda s:list(s[:1]+s[2:]),'serialize','joins with commas.',','.join)
text('double-tag','insertAll',"var list=input,idx=2,elts=['[',']'];",'Return array inserting [ and ] at index 2, clipped to end.',lambda s:list(s[:2]+'[]'+s[2:]),'markup','concatenates without separator.',''.join)
text('mask-head','adjust',"var list=input,idx=0,fn=x=>'*',_concat=s=>s.split('');",'Return array replacing first element with * if present.',lambda s:list('*'+s[1:] if s else ''),'masked','wraps concatenated text in parentheses.',lambda a:'('+''.join(a)+')')
text('offset-map','mapAccum','var list=input,acc=0,fn=(n,c)=>[n+1,[n,c]];','Return [count,array of [zero-based index,character] pairs].',lambda s:[len(s),[list(v) for v in enumerate(s)]],'symbols','extracts characters as an array.',lambda a:[v for i,v in a[1]])
text('binding','zip','var a=input,b=[1,2,3];','Pair up to three characters with 1,2,3 returning array of [character,number].',lambda s:[[c,i] for i,c in enumerate(s[:3],1)],'formatPairs','returns array of character plus decimal number strings.',lambda a:[c+str(i) for c,i in a])
text('checksum-text','reduceRight',"var list=input,acc='',fn=(x,y)=>y+'|'+x;",'Return reversed characters each prefixed by | including the first in reverse order.',lambda s:''.join('|'+c for c in reversed(s)),'wrap','surrounds string with braces.',lambda s:'{'+s+'}')
text('separator-position','strictIndexOf',"var array=input,value='!',fromIndex=0;",'Return zero-based index of first ! or -1.',lambda s:s.find('!'),'found','returns true iff index is nonnegative.',lambda n:n>=0,'lodash')
text('last-break','strictLastIndexOf',"var array=input,value='!',fromIndex=input.length-1;",'Return zero-based index of last ! or -1.',lambda s:s.rfind('!'),'oneBased','returns index plus one.',lambda n:n+1,'lodash')
text('quoted-items','arrayMap',"var array=input,iteratee=x=>'('+x+')';",'Return array of characters individually wrapped in parentheses.',lambda s:['('+c+')' for c in s],'display','joins with spaces.',' '.join,'lodash')
add('ledger-total','d3-array','src/sum','sum','','returns the sum of integer values in an array ignoring strings, fractions and null. Empty total is zero.',
    [[2,5,3,1],[5,2,3,1],[],[None,3,'4',2.5],[0,0],[-5,7,2],[4,-8,-1],[1,1,1]],lambda x:sum(v for v in x if type(v)==int),'balance','returns true if the total is negative.',lambda v:v<0)
add('inventory-keys','ramda','es/uniqBy','uniqBy','var list=input,fn=x=>x;function _Set(){var seen=[];this.add=x=>seen.indexOf(x)<0 && !!seen.push(x);}',
    'returns distinct absolute values from a signed integer array in first appearance order.',
    [[3,2,2,1],[3,3,2,1],[],[-1,1,2],[0,-2,2,0],[-3,-5,-3],[1,3,-1,9]],lambda a:list(dict.fromkeys(map(abs,a))),
    'keyList','joins the nonnegative integers using colons.',lambda a:':'.join(map(str,a)))
data=json.dumps(projects,ensure_ascii=False,indent=2).encode()
(out/'manifest.json').write_bytes(data)
(out/'freeze.json').write_text(json.dumps(dict(digest=sha(data),history=sha((out/'history.json').read_bytes()),packages=meta['packages'],sources=sources,
        split=['holdout']*2+['development']*10+['transfer']*2)))
if (out/'decisions.json').exists(): raise ValueError('already inferred')
print(sha(data))
