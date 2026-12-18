"""Closed event tables and three downstream decisions per path. No examples declare Via."""
from pathlib import Path
import sys,tarfile,json,random
from freeze_flow import witnesses
from recovery_history import extract
from replay_omissions import freeze,read,sha

specs=[
('backup-verify','all','valid damaged','sound degraded','keep rebuild','catalog repair','accept recover','any'),
('line-power','find','dark live','offline powered','isolate connect','diesel line','start stop','last'),
('class-vote','any','abstain veto','clear blocked','count cancel','majority exception','publish review','any'),
('dock-gate','takeWhile','hold toggle','closed open','deny permit','red green','wait enter','odd'),
('water-filter','dropWhile','dirty clean','unsafe safe','flush divert','waste tank','drain fill','all'),
('parcel-scan','findLast','missing located','unknown known','search stage','lookup loading','trace send','last'),
('test-suite','scan','pass fail','green red','promote reject','release debug','ship inspect','any'),
('lift-alarm','forEach','silent pulse','muted ringing','idle alert','off on','rest ring','odd'),
('meter-link','reduceRight','drop ack','broken healthy','retry release','delay now','hold proceed','all'),
('ferry-board','takeLastWhile','ashore cross','west east','rampA rampB','pierA pierB','depart return','odd'),
('photo-consent','mapAccum','private shared','hidden visible','deny allow','mask show','blur render','last'),
('proof-check','mapAccumRight','missing signed','pending approved','request close','inbox vault','remind file','all'),
('fraud-review','findIndex','clear flagged','normal suspect','accept queue','standard manual','settle investigate','any'),
('irrigation-valve','findLastIndex','idle invert','sealed flowing','lock unlock','dry wet','pause irrigate','odd')]

def route(i,x):
    key,name,signals,*rest=specs[i]
    flag=signals.split()[1]
    mode=rest[-1]
    bit=int({'last':x[-1]==flag,'all':all(v==flag for v in x),'any':flag in x,'odd':x.count(flag)%2==1}[mode])
    stem=key.split('-')[0]
    names=[name,stem+'Action',stem+'Channel',stem+'Result']
    names[1+i%3]+= 'Yes' if bit else 'No'
    return [(n+'.js',s.split()[bit]) for n,s in zip(names,rest)]

def path(i,x):
    via=[]
    for module,result in route(i,x):
        yield dict(Module=module,Input=x,Expected=result,**({'Via':via[:]} if via else {}))
        via.append(module)

def build(i,lib):
    key,name,signals,states,_,_,_,mode=specs[i]
    a,b=signals.split()
    public=[[a],[b],[a,a],[a,b],[b,a],[b,b],[a,a,b],[b,a,b]]
    rows=[next(path(i,x)) for x in public]
    raw=lib.extractfile('package/es/'+name+'.js').read().decode()
    body=raw.split('function '+name+'(')[1].split('{',1)[1].rsplit('}',1)[0]
    setup='var list=input,xs=input,acc=false,fn=x=>x==="'+b+'",pred=fn,slice=(a,b,x)=>x.slice(a,b);'
    if name.startswith('mapAccum'):setup+='fn=(a,x)=>[x,a];'
    files={name+'.js':'function '+name+'(input){'+setup+body+'}'}
    for signal in [a,b]:
        chain=route(i,[signal])
        for (_,src),(mod,dest) in zip(chain,chain[1:]):
            rows.append(dict(Module=mod,Input=src,Expected=dest))
            files[mod]='function '+mod[:-3]+'(value){return value;}'
    private=[[a]*7,[b]*7,[a,b]*5,[b,a]*6,[a,a,b,b,a],[b,b,a,a,b],[a]*9+[b],[b]*8+[a]]
    goal={'any':'at least one '+b+' occurs','last':'the last event is '+b,'odd':'the count of '+b+' is odd','all':'every event is '+b}[mode]
    return dict(Id=key,Requirement=f'{key}. {name} takes a nonempty array of {a} or {b}. Return {states.split()[1]} exactly if {goal}, otherwise {states.split()[0]}. All other functions map ONE string to ONE string as in the exhaustive examples. The host selects the downstream module by input value. Implement every file.',
        Files=files,Examples=rows,Tests=[r for x in private for r in path(i,x)])

if __name__=='__main__':
    assert __debug__
    out,archive=map(Path,sys.argv[1:]);base=out.parent
    meta=read(base/'structured-01/freeze.json')
    assert sha(archive.read_bytes())==meta['packages']['ramda'][1].upper()
    with tarfile.open(archive) as lib:
        cases=[build(i,lib) for i in range(len(specs))]
        links=witnesses(base/'projects-04')
        trained=json.dumps(extract(base)).encode()
        freeze(out,cases,['holdout']*2+['development']*10+['transfer']*2,base/'projects-04',graph=True,dispatch=True,
            links=sha(links),recovery=sha(trained),domains={'fraud-review':'payments','irrigation-valve':'agriculture'},
            packages={'ramda':meta['packages']['ramda']},sources={p['Id']:'ramda/es/'+next(iter(p['Files'])) for p in cases})
        (out/'links.json').write_bytes(links)
        (out/'recovery-training.json').write_bytes(trained)
        (out/'ramda-LICENSE.txt').write_bytes(lib.extractfile('package/LICENSE.txt').read())
    rng=random.Random(783249)
    for i,p in enumerate(cases):
        tests=[]
        for _ in range(15):
            tests.extend(path(i,rng.choices(specs[i][2].split(),k=rng.randrange(13,35))))
        p['Tests']=tests
    (out/'extra.json').write_text(json.dumps(cases))
