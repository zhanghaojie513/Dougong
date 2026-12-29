"""Read-only three-arm scoring. Missing behavior receipts never earn points."""
import json, sys, zipfile, hashlib
from pathlib import Path
from run_paired import sha
arms=dict(c="cold",s="summary",a="strategy")

def require(ok, context):
    if not ok:
        raise ValueError(context)

def read(path):
    return json.loads(path.read_bytes())

def collect(folder, batch, key, arm, witnesses, seen, evidence):
    reuse = arm!='cold'
    mode, role = ('memory','candidate') if reuse else ('cold','baseline')
    root=folder/arm
    clock=root/'wall'/f'{key}-{mode}.json'
    if not clock.exists():
        return None
    evidence.update([clock,clock.with_suffix('.start')])
    timing=read(clock)
    pin=sha(batch).upper()
    require(timing['id']==key and timing['digest']==pin and timing['reuse']==reuse
            and int(clock.with_suffix('.start').read_text())==timing['start']
            and timing['seconds']==(timing['end']-timing['start'])/1e9,clock)
    row=dict(seconds=timing['seconds'],start=timing['start'],end=timing['end'],hostError=timing['hostError'])
    folders=list(root.glob(f'.dougong-desktop/auto-harness/service/*/repository-{mode}/{pin}/{key}/{role}'))
    if not folders:
        require(timing['status']!=0,clock)
        return row
    f,=folders
    evidence.update(p for pattern in ('*','*/*') for p in f.glob(pattern) if p.is_file())
    if (f/'preparation-failure.json').exists():
        row['failure']=read(f/'preparation-failure.json')['stage']
        return row
    intent=read(f/'intent-1.json')
    uid=intent['dispatch']
    require(intent==dict(id=key,reuse=reuse,digest=pin,attempt=1,dispatch=uid) and uid not in seen,f)
    seen.add(uid)
    exp=read(f/'exposure-1.json')
    retrieval=read(f/'retrieval.json')
    lessons=witnesses if reuse else []
    require(exp['mode']==arm and exp['dispatch']==uid and exp['lessons']==lessons
            and retrieval['selected']==lessons and bool(exp['advice'])==bool(lessons),f)
    target,=read(batch.parent/'reference.json')[key]['groups']
    sites=read(f/'sites.json')
    rank=next((i for i,s in enumerate(sites,1) if s['path']==target['path'] and s['name']==target['api']),None)
    candidate_hit=bool(lessons) or any(d.get('stage') in ('eligible','contract-below-threshold') for d in retrieval.get('decisions',[]))
    row.update(rank=rank,dispatch=uid,lessons=lessons,candidateHit=candidate_hit,
               summaryExposed=bool(exp['advice']),strategyGenerated=bool(exp['suggestion']),
               **{k:exp[k] for k in ('source','system','schema','prompt')})
    if exp['suggestion']:
        require(arm=='strategy' and exp['suggestion']['witnesses']==lessons,f)
        row['site']=exp['suggestion']['site']
        row['correctSite']=row['site']['path']==target['path'] and row['site']['name']==target['api']
    if (f/'failure.json').exists():
        failure=read(f/'failure.json')
        require(failure['dispatch']==uid and failure['digest']==pin,f)
        row['failure']=failure['stage']
        if (f/'invalid-1.json').exists():
            row['rejection']=read(f/'invalid-1.json')['error']
    requests=list(f.glob('request-*.json'))
    if not requests:
        require('failure' in row,f)
        if (f/'interruption.json').exists():
            interruption=read(f/'interruption.json')
            require(interruption['dispatch']==uid,f)
            row['interruption']={k:interruption.get(k) for k in ('stage','reason','tokens','ssePayloadCount')}
        return row
    require(requests==[f/'request-1.json'],f)
    req=read(requests[0])
    require(req['dispatch']==uid and req['id']==key and req['firstOnly'] and req['coordinated']
            and req['reuse']==reuse and req['lessons']==lessons and req['protocol']=='units-v3',f)
    row.update(tokens=req['usage']['tokens'],budget=req['budget'])
    row['strategyOperation']=any(isinstance(call,dict) and isinstance(call.get('edits'),list)
        and any(isinstance(edit,dict) and edit.get('op')=='apply_strategy' for edit in call['edits'])
        for call in req['edits'])
    if (f/'boundary.json').exists():
        row['boundary']=read(f/'boundary.json')['mode']
    if 'failure' in row:
        return row
    app=read(f/'application-1.json')
    require(app['dispatch']==uid and app['exactStrategyEdit']==bool(exp['suggestion'] and
            exp['suggestion']['expected'] in app['edits']),f)
    run=read(f/'run.json')
    require(run['bills']==[row['tokens']] and run['lessons']==lessons and run['id']==key and run['reuse']==reuse,f)
    v=run['validation']
    row.update(exact=app['exactStrategyEdit'],patch=v['patchHash'])
    ref=read(batch.parent/'reference.json')[key]
    baseline=ref.get('before',[False,True,True])
    task,=[t for t in read(batch)['Tasks'] if t['Id']==key]
    require(v['baseCommit']==task['Plan']['BaseCommit'],f)
    if 'NonTargetChecks' in task['Plan']:
        controls=task['Plan']['NonTargetChecks']
        required=read(f/'protection.json')['required']
        def site(s):return (s['Path'],s['Line'],s['Name'])
        require(sorted(site(c['Protects']) for c in controls)==
                sorted((x['path'],x['line'],x['name']) for x in required),f)
        row['protectedSites']=len(required)
        expected=[(phase+'-nontarget',c['Name']) for phase in ('baseline','candidate') for c in controls]
        observed=[]
        for receipt in v['protection']:
            phase,name=receipt['phase'],receipt['name']
            observed.append((phase,name))
            require(observed==expected[:len(observed)],f)
            log=read(f/v['id']/(phase+'-'+name+'.json'))
            require(log['exitCode']==receipt['exitCode'] and log['timedOut']==receipt['timedOut'],f)
            if len(v['checks'])==2:
                require(not log['truncated'] and not log['timedOut'] and log['exitCode']==0,f)
        if len(v['checks'])==2:require(observed==expected,f)
        row['protectionReceipts']=len(observed)
    if len(v['checks'])==2:
        require(sha(f/v['id']/'candidate.diff').upper()==v['patchHash'],f)
        for control in task['Plan'].get('PreflightChecks',[]):
            if control['Name']=='neighbor':
                log=read(f/v['id']/'preflight-neighbor.json')
                require(log['exitCode']==0 and not log['timedOut'] and not log['truncated'],f)
                row['neighbor']=json.loads(control['Arguments'][-1])['api']
        before,after=[read(f/v['id']/(phase+'-behavior.json')) for phase in ('baseline','candidate')]
        require(before['exitCode']==10 and json.loads(before['output'])==baseline,f)
        if after['exitCode'] in (0,10) and not after['timedOut']:
            bits=json.loads(after['output'])
            require(len(bits)==len(baseline) and all(type(x)==bool for x in bits)
                    and all(bits)==(v['outcome']==0)==(after['exitCode']==0),f)
            row['bits']=bits
            return row
    require(v['outcome']!=0,f)
    row['unscored']=v['reason']
    return row

def passed(r):
    return bool(r.get('bits')) and all(r['bits']) and not r.get('hostError')

def summarize(rows):
    totals={}
    for arm in arms.values():
        group=[item[arm] for item in rows]
        totals[arm]=dict(passed=sum(map(passed,group)),scored=sum('bits' in r for r in group),
            knownTokens=sum(r.get('tokens',0) for r in group),metered=sum('tokens' in r for r in group),
            seconds=sum(r['seconds'] for r in group),tokens=sum(r['tokens'] for r in group) if all('tokens' in r for r in group) else None)
    comparisons={}
    for a,b in [('cold','summary'),('cold','strategy'),('summary','strategy')]:
        pairs=[(r[a],r[b]) for r in rows if 'bits' in r[a] and 'bits' in r[b]]
        exposed=[(x,y) for x,y in pairs if x['prompt']!=y['prompt']]
        def score(p):
            return dict(n=len(p),wins=sum(passed(y) and not passed(x) for x,y in p),
                losses=sum(passed(x) and not passed(y) for x,y in p),
                regressions=sum(i and not j for x,y in p for i,j in zip(x['bits'],y['bits'],strict=True)))
        comparisons[b+'-vs-'+a]=dict(scored=score(pairs),changedPrompt=score(exposed),
            secondsRatio=totals[b]['seconds']/totals[a]['seconds'],
            tokenRatio=totals[b]['tokens']/totals[a]['tokens'] if totals[a]['tokens'] and totals[b]['tokens'] else None)
        if len(rows)==10:
            stats=comparisons[b+'-vs-'+a]
            delta=totals[b]['passed']-totals[a]['passed']
            stats['firstPassDelta']=delta/10
            # Incomplete scoring invalidates the comparison even if the first-pass delta is positive.
            stats['developmentChecks']=dict(
                complete=len(pairs)==10 and all(not r[k].get('hostError') for r in rows for k in (a,b)),
                baselineFailures=totals[a]['passed']<=7,allPassed=totals[b]['passed']==10,
                quality=len(pairs)==10 and delta/10>=.05,
                noRegression=len(pairs)==10 and stats['scored']['regressions']==0,
                duration=stats['secondsRatio']<=1.5,
                tokens=stats['tokenRatio'] is not None and stats['tokenRatio']<=1.25)
            stats['eligible']=all(stats['developmentChecks'].values())
    funnel={}
    for arm in ('summary','strategy'):
        group=[item[arm] for item in rows]
        n=len(group)
        cand=sum(bool(r.get('candidateHit')) for r in group)
        exposed=sum(bool(r.get('summaryExposed')) for r in group)
        generated=sum(bool(r.get('strategyGenerated')) for r in group)
        adopted_op=sum(bool(r.get('strategyOperation')) for r in group)
        adopted_exact=sum(bool(r.get('exact')) for r in group)
        funnel[arm]=dict(
            total=n,
            candidateHits=cand,candidateHitRate=cand/n if n else 0.0,
            summaryExposed=exposed,summaryExposedRate=exposed/n if n else 0.0,
            strategyGenerated=generated,strategyGeneratedRate=generated/n if n else 0.0,
            strategyOpAdopted=adopted_op,strategyExactAdopted=adopted_exact,
            strategyAdoptionRate=(adopted_op/generated if generated else 0.0))
    return dict(totals=totals,comparisons=comparisons,experienceFunnel=funnel,rows=rows)

def audit(diagnostic,final):
    from run_ablation import orders, seal, study
    from run_convention_live import home, manifest
    cohort=home if diagnostic else study
    frozen=manifest if diagnostic else seal
    evidence={frozen,seal}
    for index in (seal,frozen):
        for name,digest in read(index).items():
            require(sha(Path(name))==digest,name)
            evidence.add(Path(name))
    seen=set()
    rows=[]
    preview=read(study/'preview.json')
    batches=sorted(home.glob('convention-*/*/batch.json')) if diagnostic else [study/'batch.json']*10
    for i,batch in enumerate(batches):
        folder=home/batch.parent.name if diagnostic else study
        key='sample' if diagnostic else f'issue-{i+1}'
        w=sorted(h['Commit'] for h in read(batch)['Experience']) if diagnostic else preview[i]['selected']
        g,=read(batch.parent/'reference.json')[key]['groups']
        row=dict(id=folder.name if diagnostic else key,api=g['api'])
        if diagnostic:
            row['expected']=g['after'][0]
        else:
            row.update(repo=g['repo'],fix=g['fix'])
            if 'public_api' in g:row['public_api']=g['public_api']
        end=0
        for code in orders[i%6]:
            arm=arms[code]
            data=collect(folder,batch,key,arm,w,seen,evidence)
            if data is None:
                require(not final,(folder,key,arm))
                break
            require(data['start']>=end,key)
            end=data['end']
            row[arm]=data
        else:
            for field in ('source','schema','system','budget'):
                require(len({str(row[a][field]) for a in arms.values() if field in row[a]})<=1,key)
            if 'prompt' in row['cold']:
                require(row['cold']['source']==row['cold']['prompt'],key)
            if w and 'site' in row['strategy'] and 'prompt' in row['summary']:
                require(row['strategy']['prompt']!=row['summary']['prompt'],key)
            if not w:
                require(len({row[a]['prompt'] for a in arms.values() if 'prompt' in row[a]})<=1,key)
            rows.append(row)
            print(row['id'],*[str(r.get('bits',r.get('rejection',r.get('failure',r.get('unscored','?'))))) for r in (row[a] for a in arms.values())])
    if not rows:
        return
    result=summarize(rows)
    result.update(dispatches=len(seen),seal=sha(frozen),model='glm-5.3-flash')
    print(result['totals'],result['comparisons'])
    if final:
        require(len(rows)==(8 if diagnostic else 10),cohort)
        if diagnostic:
            for x,y in zip(rows[::2],rows[1::2],strict=True):
                require(x['api']==y['api'] and x['expected']!=y['expected'] and x['cold']['prompt']==y['cold']['prompt'],x['id'])
        output=Path('docs/auto-harness-history')/study.name
        output.mkdir(parents=True,exist_ok=True)
        name='diagnostic' if diagnostic else 'results'
        target=output/(name+'.json')
        target.write_text(json.dumps(result,indent=2)+'\n')
        evidence.update([target.resolve(),Path(__file__).resolve()])
        archive=cohort/(name+'-evidence.zip')
        with zipfile.ZipFile(archive,'x',zipfile.ZIP_DEFLATED) as z:
            hashes={}
            for path in sorted(evidence):
                require(not path.is_symlink() and 'provider' not in path.name.lower(),path)
                label=str(path).lstrip('/')
                hashes[label]=sha(path)
                z.write(path,label)
            z.writestr('checksums.json',json.dumps(hashes,indent=2))
        with zipfile.ZipFile(archive) as z:
            require(len(z.namelist())==len(hashes)+1 and all(hashlib.sha256(z.read(k)).hexdigest()==v
                    for k,v in json.loads(z.read('checksums.json')).items()),archive)
        print(len(hashes),sha(archive))

if __name__=='__main__':
    audit('diagnostic' in sys.argv,'final' in sys.argv)
