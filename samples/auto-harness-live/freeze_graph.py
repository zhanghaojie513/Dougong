"""Independent recovery/dispatch adaptations of pinned JS utility bodies, with private path oracles."""
from pathlib import Path
import sys,tarfile,json,random
from freeze_flow import witnesses
from replay_omissions import freeze,read,sha

# root signal alphabet, routed state, dispatch label and terminal action
specs=[
('artifact-copy','arrayEachRight','busy stored corrupt','waiting ready broken','delay mount quarantine','backoff expose isolate','first'),
('seat-hold','arrayReduceRight','pending confirmed expired','open booked void','poll allocate release','refresh issue refund','last'),
('mail-outbox','arrayMap','deferred sent bounce','queued accepted failed','resend archive suppress','later delivered unsubscribed','success'),
('sensor-sync','arrayEvery','gap frame offline','unknown live down','sample update warn','reread display alarm','last'),
('build-worker','arrayFilter','reserved built aborted','active done stopped','watch collect cancel','wait publish clean','first'),
('cache-refresh','baseFindIndex','miss hit purge','absent fresh stale','fetch serve evict','load render drop','error'),
('invoice-import','arrayReduce','locked matched invalid','held cleared disputed','delay reconcile flag','requeue settle inspect','error'),
('ticket-print','baseSum','jam printed torn','blocked complete ruined','repair seal discard','retry finish replace','success'),
('image-ingest','baseTimes','partial uploaded rejected','receiving valid bad','resume index remove','continue show erase','first'),
('fleet-link','arrayEach','silent ping lost','searching connected detached','scan attach detach','probe online offline','last'),
('archive-check','arraySome','timeout verified mismatch','retry sound damaged','again keep restore','schedule retain recover','error'),
('audio-render','arrayPush','stall saved underrun','buffering final glitched','fill commit rerender','resume play rebuild','success'),
('provider-retry','arrayIncludes','429 200 401','transient completed permanent','backoff deliver stop','reschedule returnText reportError','first'),
('cold-storage','arrayIncludesWith','calibrating normal excursion','pending stable unsafe','sample release hold','measure ship quarantine','error')]
def rules(i):
    mode=specs[i][-1]
    return {'first':'Skip initial temporary signals, then latch the first decisive signal forever.',
      'last':'The newest signal always replaces the previous state, even after success or failure.',
      'error':'A failure is permanent. Otherwise use the most recent signal, even after success.',
      'success':'Success is permanent. Otherwise use the most recent signal, even after failure.'}[mode]

def route(i,x):
    _,name,events,states,labels,actions,mode=specs[i]
    seq=[events.split().index(c) for c in x]
    if mode=='first':k=next((n for n in seq if n),0)
    elif mode=='last':k=seq[-1]
    elif mode=='error':k=2 if 2 in seq else seq[-1]
    else:k=1 if 1 in seq else seq[-1]
    stem=specs[i][0].split('-')[0]
    branch=stem+('Ok' if k==1 else 'Fallback')
    middle,final=(stem+'Dispatch',branch) if i%2==0 else (branch,stem+'Commit')
    return [(name+'.js',states.split()[k]),(middle+'.js',labels.split()[k]),(final+'.js',actions.split()[k])]

def path(i,x):
    via=[]
    for module,result in route(i,x):
        yield dict(Module=module,Input=x,Expected=result,**({'Via':via[:]} if via else {}))
        via.append(module)

def build(i,lib):
    key,name,events,states,labels,actions,mode=specs[i]
    a,b,c=events.split()
    public=[[a],[b],[c],[a,a],[a,b],[a,c],[b,a],[c,a],[a,a,b]]
    rows=[next(path(i,x)) for x in public]
    raw=lib.extractfile('package/_'+name+'.js').read().decode()
    body=raw[raw.index('function '+name+'('):].split('module.exports')[0].split('{',1)[1]
    code='function '+name+'(input){var array=input,n=input.length,iteratee=x=>x,predicate=x=>false,fromIndex=0,fromRight=false,accumulator=null,initAccum=false,values=[],value=null,comparator=(x,y)=>x===y,baseIndexOf=(a,v)=>a.indexOf(v);'+body
    files={name+'.js':code}
    for signal in [a,b,c]:
        chain=route(i,[signal])
        for (_,src),(mod,dest) in zip(chain,chain[1:]):
            rows.append(dict(Module=mod,Input=src,Expected=dest))
            files[mod]='function '+mod[:-3]+'(value){return value;}'
    secret=[[a]*8,[a]*7+[b],[a]*7+[c],[b,c,a,c],[c,b,a,b],[a,c,b,b,a],[b,b,a,c,c],[c,c,a,b,b],[b,a,c,a,b,a,c]]
    tests=[r for x in secret for r in path(i,x)]
    goal=f'{key}: {name} consumes a nonempty event array. Signals in order: temporary={a}, success={b}, failure={c}. {rules(i)} Use the singleton mappings to return the resulting state string. Other files each take ONE string and return the mapped string shown by the examples. The host routes by that value. Update all four functions.'
    return dict(Id=key,Requirement=goal,Files=files,Examples=rows,Tests=tests)

if __name__=='__main__':
    assert __debug__
    out,archive=map(Path,sys.argv[1:])
    base=out.parent;meta=read(base/'flow-01/freeze.json')
    assert sha(archive.read_bytes())==meta['packages']['lodash'][1].upper()
    with tarfile.open(archive) as lib:
        cases=[build(i,lib) for i in range(len(specs))]
        links=witnesses(base/'projects-04')
        freeze(out,cases,['holdout']*2+['development']*10+['transfer']*2,base/'projects-04',graph=True,
            links=sha(links),domains={'provider-retry':'inference','cold-storage':'distribution'},
            packages=meta['packages'],sources={p['Id']:'lodash/_'+next(iter(p['Files'])) for p in cases})
        (out/'links.json').write_bytes(links)
        (out/'lodash-LICENSE.txt').write_bytes(lib.extractfile('package/LICENSE').read())
    rng=random.Random(81914)
    for i,p in enumerate(cases):
        additional=[]
        while len(additional)<60:
            x=rng.choices(specs[i][2].split(),k=rng.randrange(10,25))
            additional.extend(path(i,x))
        p['Tests']=additional
    (out/'extra.json').write_text(json.dumps(cases))
