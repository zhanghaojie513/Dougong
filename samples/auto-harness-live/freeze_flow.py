"""Separate flow portfolio. Use a pinned utility body and a second business consumer per task."""
from replay_omissions import read,sha,freeze,history
from pathlib import Path
import sys,tarfile,json

machines={
 'library-loan':('arrayEachRight','available borrowed overdue','borrow expire return','borrowed available available borrowed overdue available overdue overdue available'),
 'print-spool':('arrayReduceRight','ready printing jammed','start jam reset','printing ready ready printing jammed ready jammed jammed ready'),
 'parking-gate':('arrayMap','locked unlocked raised','pay lift exit','unlocked locked locked unlocked raised locked raised raised locked'),
 'thermostat':('arrayEvery','idle heating cooling','cold hot stable','heating cooling idle heating cooling idle heating cooling idle'),
 'rail-signal':('arrayFilter','red green yellow','clear caution stop','green red red green yellow red yellow yellow red'),
 'lab-sample':('baseFindIndex','new tested released','test approve recall','tested new new tested released new released released new')}
groups={
 'orchard-yield':('arrayReduce','plot','weight','max'),
 'race-times':('baseSum','runner','seconds','min'),
 'gallery-order':('baseTimes','room','work','collect'),
 'clinic-intake':('arrayEach','ward','arrival','first')}
texts={
 'mail-header':('asciiToArray',{'%':'%25','\r':'%0D','\n':'%0A','a':'a'}),
 'wiki-title':('baseRepeat',{'&':'&amp;','[':'&#91;',']':'&#93;','x':'x'}),
 'catalog-tag':('baseTrim',{'#':'%23',':':'%3A','+':'%2B','b':'b'}),
 'music-credit':('stringToArray',{'\\':'\\\\',';':'\\;',',':'\\,','p':'p'})}

def table(k):
    _,states,events,values=machines[k]
    it=iter(values.split())
    return {s:{e:next(it) for e in events.split()} for s in states.split()}

def oracle(k,x):
    if k in texts:return ''.join(texts[k][1].get(c,c) for c in x)
    if k in machines:
        state=x['state']
        for event in x['events']:state=table(k)[state][event]
        return state
    _,field,val,mode=groups[k]
    bins={}
    for r in x:bins.setdefault(r[field],[]).append(r[val])
    return {n:{'max':max(a),'min':min(a),'first':a[0],'collect':a}[mode] for n,a in bins.items()}

def render(k,x):
    if k in texts:return len(x)
    if k in groups:return sorted(x)
    return x==machines[k][1].split()[-1]

def build(k,lib):
    name=({**machines,**groups,**texts})[k][0]
    raw=lib.extractfile('package/_'+name+'.js').read().decode()
    function=raw[raw.index('function '+name+'('):].split('module.exports')[0]
    setup=''
    if k in machines:
        states=list(table(k));events=list(table(k)[states[0]])
        setup='var array=input.events,iteratee=(x)=>x,predicate=()=>false,accumulator=input.state,initAccum=false,fromRight=false,fromIndex=0;'
        public=[dict(state=s,events=[e]) for s in states for e in events]+[dict(state=states[0],events=events[:2]),dict(state=states[1],events=events[::-1][:2])]
        private=[dict(state=s,events=es) for s in states for es in [[],events*2,events[::-1]*2,[events[1]]*5]]
        goal='Replay events left to right on the starting state per the complete single-step table. Return the final state string. Empty events preserve state.'
        summary='is a predicate on that output string. Accept only '+states[-1]+'.'
        direct=states
    elif k in groups:
        _,field,val,op=groups[k]
        setup='var array=input,iteratee=(a)=>a,accumulator={},initAccum=false,n=input.length;'
        def make(*pairs):return [{field:a,val:b} for a,b in pairs]
        public=[make(('a',7)),make(('n',10),('n',3)),make(('d',1),('d',5)),make(('z',8),('c',2),('z',4))]
        private=[[],make(('east',-2),('west',8),('east',5)),make(('oak',8),('oak',8),('oak',6)),make(('level',2),('floor',0)),make(('box',-1))]
        goal=f'Group input records by arbitrary string {field}. Map each own key to the '+dict(first='first',max='largest',min='smallest',collect='array of all in input order')[op]+f' {val}. Empty array gives an empty object.'
        summary='lists own keys of this output object in ascending lexicographic order.'
        direct=[oracle(k,x) for x in public]
    else:
        setup="var string=input,n=2,MAX_SAFE_INTEGER=9007199254740991,reTrimStart=/^ +/,trimmedEndIndex=x=>x.length-1,hasUnicode=()=>false,asciiToArray=x=>x.split('');"
        a,b,c,d=texts[k][1]
        public=[a,b,c,d,a+d,b+c,c+d+a]
        private=['',b*4,'é'+a+'🌺',d+b+a+c,d*2+c,'山𠮴',c+a+b+d+d]
        goal='Encode characters in a single pass using the public mappings. All unlisted characters stay unchanged.'
        summary='takes the first result directly and returns the number of Unicode code points of the resulting string.'
        direct=[oracle(k,x) for x in public[:4]]
    code='function '+name+'(input){'+setup+function.split('{',1)[1]
    consumer='report'+''.join(w.title() for w in k.split('-'))
    left=name+'.js';right=consumer+'.js'
    examples=[];tests=[];seen=[]
    for x in direct:
        examples.append(dict(Module=right,Input=x,Expected=render(k,x)));seen.append(x)
    for dest,inputs in [(examples,public),(tests,private)]:
        for i,x in enumerate(inputs):
            mid=oracle(k,x);end=render(k,mid)
            dest.append(dict(Module=left,Input=x,Expected=mid))
            if dest is tests and mid not in seen:
                dest.append(dict(Module=right,Input=mid,Expected=end));seen.append(mid)
            if dest is tests or i==0:dest.append(dict(Module=right,Via=[left],Input=x,Expected=end))
    return dict(Id=k,Requirement=f'{name}: {goal} {consumer} {summary} Change both files.',
        Files={left:code,right:'function '+consumer+'(x){return null;}'},Examples=examples,Tests=tests)

def witnesses(old):
    root,=[d.parent for d in old.glob('.dougong-desktop/auto-harness/service/*/contract.json')]
    projects={sha(sha(p['Id'])):p for p in read(old/'manifest.json')}
    result=[]
    for row in history(old):
        eid=row['evidenceId']
        f=read(root/'feedback'/(eid+'.json'))
        p=projects[f['id']]
        result.append(dict(evidenceId=eid,files=p['Files'],examples=p['Examples'],
                           receipt=read(root/'executions'/(eid+'.json'))['output']))
    return json.dumps(result).encode()

if __name__=='__main__':
    assert __debug__
    out,archive=map(Path,sys.argv[1:])
    base=out.parent;meta=read(base/'structured-01/freeze.json')
    assert sha(archive.read_bytes())==meta['packages']['lodash'][1].upper()
    order=['library-loan','mail-header','print-spool','parking-gate','thermostat','rail-signal','orchard-yield','race-times','gallery-order','clinic-intake','wiki-title','catalog-tag','lab-sample','music-credit']
    with tarfile.open(archive) as lib:
        cases=[build(k,lib) for k in order]
        links=witnesses(base/'projects-04')
        freeze(out,cases,['holdout']*2+['development']*10+['transfer']*2,base/'projects-04',
            links=sha(links),domains={'lab-sample':'diagnostics','music-credit':'publishing'},
            packages={'lodash':meta['packages']['lodash']},sources={p['Id']:'lodash/_'+next(iter(p['Files'])) for p in cases})
        (out/'links.json').write_bytes(links)
        (out/'lodash-LICENSE.txt').write_bytes(lib.extractfile('package/LICENSE').read())
