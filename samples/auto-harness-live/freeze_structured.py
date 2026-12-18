"""Freeze distinct public utility adaptations and independent, host-side reference functions."""
from replay_omissions import freeze,read,sha
from pathlib import Path
import sys,tarfile

texts={
 'literal-quote':('lodash','_escapeStringChar','escapeStringChar',{"'":"\\'",'\n':'\\n','a':'a','\\':'\\\\'}),
 'markup-label':('lodash','escape','escape',{'<':'&lt;','>':'&gt;','&':'&amp;','z':'z'}),
 'path-token':('ramda','es/replace','replace',{'/':'~1','~':'~0','b':'b','🦉':'🦉'}),
 'record-field':('lodash','replace','replace',{'|':'%7C','%':'%25','q':'q',' ':'%20'})}
groups={
 'sensor-floor':('lodash','_arrayAggregator','arrayAggregator','site','reading','min'),
 'book-index':('ramda','es/reduceBy','reduceBy','shelf','number','collect'),
 'first-contact':('lodash','_baseAggregator','baseAggregator','person','time','first'),
 'dispatch-board':('lodash','_baseInverter','baseInverter','team','ticket','last'),
 'market-high':('ramda','es/forEachObjIndexed','forEachObjIndexed','market','price','max')}
machines={
 'player':('lodash','_arrayEach','arrayEach','stopped playing paused','start pause stop','playing stopped stopped playing paused stopped playing paused stopped'),
 'ticket':('ramda','es/forEach','forEach','open assigned closed','claim close reopen','assigned closed open assigned closed assigned closed closed open'),
 'lamp':('lodash','_baseReduce','baseReduce','off dim bright','cycle reset','dim off bright off off off'),
 'basket':('lodash','_arraySome','arraySome','empty filled paid','add clear pay','filled empty empty filled empty paid paid paid paid'),
 'parcel':('ramda','es/mapAccumRight','mapAccumRight','packed shipped delivered','send receive return','shipped packed packed shipped delivered packed delivered delivered packed')}

def table(key):
    _,_,_,states,events,targets=machines[key]
    targets=iter(targets.split())
    return {s:{e:next(targets) for e in events.split()} for s in states.split()}

def oracle(key,x):
    if key in texts:return ''.join(texts[key][-1].get(c,c) for c in x)
    if key in machines:
        rules=table(key);s=x['state']
        for e in x['events']:s=rules[s][e]
        return s
    k,v,op=groups[key][-3:]
    bins={}
    for r in x:bins.setdefault(r[k],[]).append(r[v])
    return {n:{'first':a[0],'last':a[-1],'max':max(a),'min':min(a),'collect':a}[op] for n,a in bins.items()}

def main(out,cache,old):
    meta=read(old/'freeze.json')
    libs={}
    for pkg in ['ramda','lodash']:
        raw=cache/('dgb-'+pkg+'.tgz')
        assert sha(raw.read_bytes())==meta['packages'][pkg][1].upper()
        libs[pkg]=tarfile.open(raw)
    cases=[]; sources={}
    order=['literal-quote','player','markup-label','path-token','record-field','sensor-floor','book-index','first-contact','dispatch-board','ticket','lamp','basket','market-high','parcel']
    for key in order:
        pkg,path,name=({**texts,**groups,**machines})[key][:3]
        raw=libs[pkg].extractfile('package/'+path+'.js').read().decode()
        sources[key]=pkg+'/'+path
        body=raw.split('function '+name+'(')[-1].split('{',1)[1].split('module.exports')[0].rsplit('}',1)[0]
        if key in texts:
            mapping=texts[key][-1]
            a,b,c,d=mapping
            public=[a,b,c,d,a+c,b+d,c+a+b]
            private=['',a*4,'data'+d+c,b+c+a+d+b,c*2+d*2,'界'+a+'😺',a+d+c+a+d]
            goal='Encode every input character exactly once per the public single-symbol examples. All unlisted characters stay unchanged. No second pass.'
            if path=='_escapeStringChar':code=raw.split('module.exports')[0]
            elif path=='escape':code='function escape(string){var toString=String,reHasUnescapedHtml=/[&<>]/,reUnescapedHtml=/[&<>]/g,escapeHtmlChar=c=>({"&":"&amp;","<":"&lt;",">":"&gt;"})[c];'+body+'}'
            elif pkg=='ramda':code="function replace(str){var regex='/',replacement='~1';"+body+'}'
            else:code='function replace(){var toString=String;'+body+'}'
            adapter='returns the number of Unicode code points of the resulting string.'
            render=len
        elif key in groups:
            k,v,op=groups[key][-3:]
            make=lambda t:[{k:n,v:i} for n,i in t]
            public=[make([('a',3)]),make([('q',9),('q',2)]),make([('b',1),('b',6)]),make([('z',8),('w',5),('z',4)])]
            private=[[],make([('north',0),('east',11),('north',-3)]),make([('m',9),('m',9),('m',2)]),make([('23',0),('a',-8)]),make([('west',-4),('west',1)])]
            goal=f'Group a record array by arbitrary string {k}. Output a JSON object with each key mapped to '+dict(first='first',last='last',max='maximum',min='minimum',collect='an array in encounter order of all')[op]+f' {v} value(s). Empty input gives an empty object.'
            if name=='reduceBy':
                setup=f'var list=input,valueFn=(a,e)=>a.concat([e.{v}]),valueAcc=[],keyFn=e=>e.{k},_xwrap=f=>f,_has=(k,o)=>Object.hasOwn(o,k),_clone=a=>a.slice(),_xReduce=(f,a,x)=>x.reduce(f,a);'
            elif name=='forEachObjIndexed':setup='var obj=input,keys=Object.keys,fn=()=>{};'
            elif name=='baseInverter':setup='var object=input,baseForOwn=(a,f)=>a.forEach(f),setter=()=>{},iteratee=x=>x,accumulator={};'
            else:setup=f'var array=input,collection=input,baseEach=(a,f)=>a.forEach(f),accumulator={{}},iteratee=r=>r.{k},setter=(a,r,n)=>a[n]=r.{v};'
            code='function '+name+'(input){'+setup+body+'}'
            adapter='returns the sorted list of own keys, ascending lexicographically.'
            render=sorted
        else:
            rules=table(key);states=list(rules);events=list(rules[states[0]])
            public=[dict(state=s,events=[e]) for s in states for e in events]+[dict(state=states[0],events=events[:2]),dict(state=states[1],events=events[::-1][:2])]
            private=[dict(state=s,events=seq) for s in states for seq in [[],events*2,events[::-1]*3,[events[0]]*5]]
            goal='Given {state,events}, replay every event left to right according to the complete single-event examples. Return final state string, unchanged for no events.'
            setup={'arrayEach':'var array=input.events,iteratee=()=>true;', 'forEach':'var list=input.events,fn=()=>{};', 'baseReduce':'var collection=input.events,iteratee=(s,e)=>e,accumulator=input.state,initAccum=false,eachFunc=(a,f)=>a.forEach(f);','arraySome':'var array=input.events,predicate=()=>false;','mapAccumRight':'var list=input.events,acc=input.state,fn=(s,e)=>[s,e];'}[name]
            code='function '+name+'(input){'+setup+body+'}'
            adapter='returns true exactly when the state equals '+states[-1]+'.'
            render=lambda s:s==states[-1]
        second='report'+''.join(s.title() for s in key.split('-'))
        left=name+'.js';right=second+'.js'
        examples=[];tests=[]
        seen=set()
        for ispublic,items in [(True,public),(False,private)]:
            for i,x in enumerate(items):
                y=oracle(key,x);z=render(y)
                rows=examples if ispublic else tests
                rows.append(dict(Module=left,Input=x,Expected=y))
                if not ispublic or i==0:
                    if repr(y) not in seen:rows.append(dict(Module=right,Input=y,Expected=z));seen.add(repr(y))
                    rows.append(dict(Module=right,Via=[left],Input=x,Expected=z))
        cases.append(dict(Id=key,Requirement=name+': '+goal+' '+second+' takes the first result directly and '+adapter+' Change both implementations.',
            Files={left:code,right:'function '+second+'(input){throw Error("not implemented");}'},Examples=examples,Tests=tests))
    freeze(out,cases,['holdout']*2+['development']*10+['transfer']*2,old.parent/'projects-04',
           domains={'market-high':'markets','parcel':'logistics'},packages={p:meta['packages'][p] for p in libs},sources=sources)
    for pkg,t in libs.items():(out/(pkg+'-LICENSE.txt')).write_bytes(t.extractfile('package/LICENSE'+('.txt' if pkg=='ramda' else '')).read())
if __name__=='__main__':main(*map(Path,sys.argv[1:]))
