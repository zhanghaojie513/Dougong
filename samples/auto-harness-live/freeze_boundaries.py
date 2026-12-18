"""Build one independent migration suite from pinned npm tarballs, without installing them."""
from pathlib import Path
import hashlib
import io
import json
import re
import sys
import tarfile
import urllib.request

packages={
    'ramda':('0.30.1','76a1e5c64d5e46c58067f90fb556f7e803bcc741228312ce8bb88035a2157d9a'),
    'lodash':('4.17.21','6a087ac9e5702a0c9d60fbcd48696012646ec8df1491dea472b150e79fcaf804'),
    'd3-array':('3.2.4','6dbf3f2be39e48f86775be6e166a5d3e5a585ca7144453cd6ad1912f5ae4417f')}
out=Path(sys.argv[1])
out.mkdir(parents=True,exist_ok=False)
archives={}
for name,(version,expected) in packages.items():
    raw=(Path(sys.argv[2])/('dgb-'+name+'.tgz')).read_bytes() if len(sys.argv)>2 else urllib.request.urlopen(
        f'https://registry.npmjs.org/{name}/-/{name}-{version}.tgz',timeout=30).read()
    if hashlib.sha256(raw).hexdigest()!=expected:
        raise ValueError('Package changed: '+name)
    archive=tarfile.open(fileobj=io.BytesIO(raw))
    archives[name]=archive
    license_name='package/LICENSE.txt' if name=='ramda' else 'package/LICENSE'
    (out/(name+'-LICENSE.txt')).write_bytes(archive.extractfile(license_name).read())

projects=[]
sources={}


def source(pkg,path):
    return archives[pkg].extractfile('package/'+path+'.js').read().decode()


def enroll(task,origin,goal,a,code,b,tests,relation):
    sources[task]=origin
    def probes(row,public):
        x,y,z=row
        return [dict(Module=a+'.js',Input=x,Expected=y,**({'Relation':relation} if public else {})),
                dict(Module=b+'.js',Input=y,Expected=z),
                dict(Module=b+'.js',Via=[a+'.js'],Input=x,Expected=z)]
    seen={}
    def unique(rows):
        for probe in rows:
            key=(probe['Module'],tuple(probe.get('Via',[])),json.dumps(probe['Input'],sort_keys=True))
            expected=json.dumps(probe['Expected'],sort_keys=True)
            if key in seen:
                if seen[key]!=expected:
                    raise ValueError('Conflicting expectations: '+task)
                continue
            seen[key]=expected
            yield probe
    projects.append(dict(Id=task,Requirement=goal+' Implement both modules; the second accepts the first stage result directly.',
                         Files={a+'.js':code,b+'.js':f'function {b}(input){{throw new Error("not implemented");}}'},
                         Examples=list(unique(probes(tests[0],True))),Tests=list(unique(p for row in tests[1:] for p in probes(row,False)))))


def text_task(task,path,fn,initial,goal,model,b,description,adapter,seed):
    rows=[]
    for s in [seed,'','😺z','x😺q🧩','𐐷','ábc','xyzxyz']:
        v=model(s)
        rows.append((s,v,adapter(v)))
    enroll(task,path,'Migrate '+fn+' to Unicode code point semantics on a string. '+goal+' '+b+' '+description,fn,initial,b,rows,'rename-symbol')


def ramda(task,path,fn,setup,goal,model,b,description,adapter,seed):
    raw=source('ramda','es/'+path)
    body=raw.split('function '+('_' if fn in ('nth','aperture','intersperse') else '')+fn+'(')[-1].split('{',1)[1].rsplit('}',1)[0]
    if 'export default' in body or body==raw:
        raise ValueError(path)
    body=body.replace('_isString(list)',"typeof list === 'string'").replace('_isNumber(list.length)',"typeof list.length === 'number'")
    code='function '+fn+'(input){\n  '+setup+body+'}'
    text_task(task,'ramda/es/'+path,fn,code,goal,model,b,description,adapter,seed)


# Different codebase for the holdout. Adapt the ASCII helper and fixed-index base slice to string inputs.
ascii_code=source('lodash','_asciiToArray').split('module.exports')[0].strip()
text_task('token-display','lodash/_asciiToArray','asciiToArray',ascii_code,
          'Return one string per code point in an array.',list,'columns','joins the array with |.','|'.join,'aabc')
slice_src=source('lodash','_baseSlice').split('function baseSlice(array, start, end) {')[1].split('module.exports')[0]
text_task('substring-window','lodash/_baseSlice','baseSlice','function baseSlice(array){var start=1,end=4;'+slice_src,
          'Return an array of the code points at indices 1 through 3 inclusive, clipped to length.',lambda s:list(s[1:4]),
          'renderWindow','concatenates the array inside square brackets.',lambda x:'['+''.join(x)+']','abcde')
ramda('reverse-label','reverse','reverse','var list=input;', 'Return the reversed string.',lambda s:s[::-1],
      'label','returns the string wrapped in parentheses.',lambda x:'('+x+')','abca')
ramda('trailing-symbol','internal/_nth','nth','var list=input,offset=-1;','Return last character or empty string.',lambda s:s[-1:],
      'nonempty','returns true if the string is nonempty.',bool,'bca')
ramda('count-columns','length','length','var list=input;','Return the number of code points.',len,
      'width','takes a count and returns that many hyphens.',lambda n:'-'*n,'abba')
ramda('preview-start','take','take','var xs=input,n=2; function slice(a,b,s){return s.slice(a,b);}', 'Return first two characters as a string.',lambda s:s[:2],
      'decorate','appends … only when input is nonempty.',lambda s:s+'…' if s else '','abc')
ramda('strip-marker','drop','drop','var xs=input,n=1; function slice(a,b,s){return s.slice(a,b);}', 'Remove the first character and return the rest.',lambda s:s[1:],
      'mark','prepends # to the string including empty input.',lambda s:'#'+s,'abc')
ramda('suffix-index','takeLast','takeLast','var xs=input,n=2; function drop(n,s){return s.slice(Math.max(0,n));}', 'Return last two characters or entire shorter string.',lambda s:s[-2:],
      'tokens','returns the characters as an array of Unicode code points.',list,'bca')
ramda('cursor-split','splitAt','splitAt','var index=1,array=input; function slice(a,b,s){return s.slice(a,b);} function length(s){return s.length;}',
      'Return [first character,rest] as two strings even for empty input.',lambda s:[s[:1],s[1:]],
      'cursor','joins the two strings with |.','|'.join,'abc')
ramda('chunk-export','splitEvery','splitEvery','var n=2,list=input; function slice(a,b,s){return s.slice(a,b);}',
      'Return array of consecutive chunks of two characters retaining last partial chunk.',lambda s:[s[i:i+2] for i in range(0,len(s),2)],
      'joinBlocks','joins chunks with a slash.','/'.join,'abc')
ramda('search-bigrams','internal/_aperture','aperture','var n=2,list=input;',
      'Return all overlapping pairs of consecutive characters as array of two-element arrays.',lambda s:[list(s[i:i+2]) for i in range(len(s)-1)],
      'keys','joins each pair into a string and returns the array of strings.',lambda arr:[''.join(x) for x in arr],'abc')
ramda('spaced-caption','intersperse','intersperse',"var separator='-',list=input;",
      "Return array of characters interspersed with '-' between each adjacent pair.",lambda s:list('-'.join(s)),
      'caption','concatenates the array into one string.',''.join,'abc')
enroll('range-summary','d3-array/src/extent','Adapt extent to accept only finite numbers, ignoring strings and null, returning [min,max] or null for none. spread takes that pair and returns max minus min, or null when given null.',
       'extent',source('d3-array','src/extent').replace('export default ',''),'spread',
       [([5,1,3],[1,5],4),([],None,None),([None,2,'9',-1],[-1,2],3),([0],[0,0],0),([1,8,8,4],[1,8],7)],'permutation')
uniq=source('lodash','_baseSortedUniq').split('function baseSortedUniq(array, iteratee) {')[1].split('module.exports')[0]
enroll('catalogue-dedupe','lodash/_baseSortedUniq','Extend baseSortedUniq for unsorted integer arrays; preserve order of FIRST occurrence. rankIds maps each distinct integer in the resulting array to its 1-based position in a JSON object.',
       'baseSortedUniq','function baseSortedUniq(array){var iteratee; function eq(a,b){return a===b;}'+uniq,'rankIds',
       [([3,3,1],[3,1],{'3':1,'1':2}),([],[],{}),([10,0,10,-3],[10,0,-3],{'10':1,'0':2,'-3':3}),([1,2,1,2],[1,2],{'1':1,'2':2})],'idempotent')
data=json.dumps(projects,ensure_ascii=False,indent=2).encode()
(out/'manifest.json').write_bytes(data)
meta=dict(digest=hashlib.sha256(data).hexdigest().upper(),packages=packages,sources=sources,
          split=['holdout']*2+['development']*10+['transfer']*2)
(out/'freeze.json').write_text(json.dumps(meta))
print(meta['digest'])
