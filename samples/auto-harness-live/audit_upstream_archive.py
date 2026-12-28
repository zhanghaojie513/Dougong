"""Offline, read-only. Pin archive externally. No model, checkout or archived code execution."""
import hashlib,json,sys,re
from pathlib import Path
from zipfile import ZipFile

def sha(b):return hashlib.sha256(b).hexdigest()
def check(condition,where):
    if not condition:raise ValueError(where)

def audit(z):
    def read(p):return json.loads(z.read(p))
    hashes=read('checksums.json')
    check(len(z.namelist())==len(hashes)+1,'unexpected entries')
    for name,digest in hashes.items():check(sha(z.read(name))==digest,name)
    root,=[p[:-9] for p in hashes if p.endswith('/seal.json')]
    for p,h in read(root+'seal.json').items():check(hashes[p.removeprefix('../')]==h,p)
    journal=any(Path(x).name=='run_paired.py' for x in read(root+'seal.json'))
    manifest=read(root+'batch.json')
    pin=hashes[root+'batch.json'].upper()
    tasks=manifest['Tasks']
    refs=read(root+'reference.json')
    check(len(tasks)==len({t['Id'] for t in tasks})==14,'split')
    train=read(root+'training.json')
    history=manifest['Experience']
    check(len(train)==len(history),'history')
    for g,h in zip(train,history):
        check(h['Commit']==g['fix'] and h['Before']==g['bits'] and any(g['bits']) and not all(g['bits']) and all(h['After']),'witness')
    prior={g['fix'] for g in train}
    fixes={g['fix'] for item in refs.values() for g in item['groups']}
    check(not prior.intersection(fixes),'training overlap')
    symptom=any(t.get('SymptomOnly') for t in tasks)
    if symptom:
        check(all(t.get('SymptomOnly') for t in tasks),'mixed search modes')
        print('Pre-delivery reconnects', z.read(root+'study.log').count(b'TLS connection closed before HTTP delivery, reconnect'))
    print('Frozen upstream commits',len(fixes))
    seen=set()
    metrics={}
    pairs={}
    for i,t in enumerate(tasks):
        key=t['Id']
        check(not t['Locations'] and not t['Plan']['AllowedFiles'] and t['Upstream'],key)
        ref=refs[key]
        expected={g['path'] for g in ref['groups']}
        check(all(not all(g['bits']) for g in ref['groups']) and ref['before']==sum((g['bits'] for g in ref['groups']),[]),key)
        if symptom:
            for g in ref['groups']:
                check(g['path'] not in t['Problem'] and not re.search(r'\b'+re.escape(g['api'])+r'\b',t['Problem'],re.I),key)
        previous=None
        for arm,role in [('cold','baseline'),('memory','candidate')]:
            clock=root+'wall/'+key+'-'+arm
            if clock+'.start' not in hashes:continue
            section='development' if i<10 else 'held' if i<12 else 'transfer'
            values=metrics.setdefault((section,arm),dict(attempts=0,complete=0,exactFiles=0,passed=0,checks=0,total=0,tokens=0,seconds=0,history=0))
            values['attempts']+=1
            if clock+'.json' not in hashes:
                # A killed host may have a metered first response but no final wall receipt.
                # Count its bill and dispatch. Never impute a duration or award a pass.
                check(root+'policy-store/active/repository-repair.json' not in hashes,clock)
                values['missingDuration']=values.get('missingDuration',0)+1
                suffix='/repository-'+arm+'/'+pin+'/'+key+'/'+role+'/'
                requests=[n for n in hashes if suffix+'request-' in n]
                if requests:
                    check(len(requests)==1 and requests[0].endswith('/request-1.json'),key)
                    r=read(requests[0])
                    check(r['id']==key and r['reuse']==(arm=='memory') and r['firstOnly'] and r['dispatch'] not in seen,key)
                    check(set(r['lessons'])<=prior and (arm=='memory' or not r['lessons']),key)
                    seen.add(r['dispatch'])
                    values['tokens']+=r['usage']['tokens']
                    values['history']+=int(bool(r['lessons']))
                print('Missing end',clock)
                continue
            rec=read(clock+'.json')
            check(rec['id']==key and rec['digest']==pin and rec['reuse']==(arm=='memory') and int(z.read(clock+'.start'))==rec['start'],clock)
            check(rec['seconds']==(rec['end']-rec['start'])/1e9,clock)
            values['seconds']+=rec['seconds']
            suffix='/repository-'+arm+'/'+pin+'/'+key+'/'+role+'/'
            folders=[n[:-7] for n in hashes if n.endswith(suffix+'started')]
            if not folders:
                check(rec['status']!=0,clock)
                continue
            folder,=folders
            requests=[n for n in hashes if n.startswith(folder+'request-')]
            prep,failed=folder+'preparation-failure.json',folder+'failure.json'
            intent=folder+'intent-1.json'
            interrupted=folder+'interruption.json' in hashes
            if journal and (requests or failed in hashes or interrupted):
                call=read(intent)
                check(call==dict(id=key,reuse=rec['reuse'],digest=pin,attempt=1,dispatch=call['dispatch'])
                      and call['dispatch'] and call['dispatch'] not in seen,clock)
                check(not any(n.startswith(folder+'intent-') and n!=intent for n in hashes),clock)
                if requests:check(read(requests[0])['dispatch']==call['dispatch'],clock)
                if interrupted:check(read(folder+'interruption.json')['dispatch']==call['dispatch'] and not requests,clock)
            if journal and (prep in hashes or failed in hashes):
                sent=failed in hashes
                failure=read(failed if sent else prep)
                check(failure['id']==key and failure['reuse']==rec['reuse'] and failure['digest']==pin
                      and failure['stage'] and failure['error'] and 0<=failure['seconds']<=rec['seconds']
                      and failure['dispatched'] is sent and failure['attempt']==int(sent)
                      and failure.get('dispatch')==(call['dispatch'] if sent else None)
                      and folder+'run.json' not in hashes and root+'policy-store/active/repository-repair.json' not in hashes,clock)
                if not sent:
                    check(not requests and not interrupted and intent not in hashes,clock)
                else:
                    check(prep not in hashes,clock)
                values['failures']=values.get('failures',0)+1
                print('Failure',key,arm,failure['stage'],failure['error'])
                if not requests and not interrupted:
                    if sent:
                        seen.add(call['dispatch'])
                        values['missingUsage']=values.get('missingUsage',0)+1
                    continue
            if not requests:
                # IPC completion alone does not imply a model response.
                interrupted=folder+'interruption.json' in hashes
                check(rec['status']!=0 or (interrupted and rec.get('state')=='completed'),clock)
                if interrupted:
                    check(folder+'run.json' not in hashes and
                          root+'policy-store/active/repository-repair.json' not in hashes,clock)
                    stop=read(folder+'interruption.json')
                    check(stop['id']==key and stop['reuse']==rec['reuse'] and
                          0<stop['seconds']<=rec['seconds'] and stop['dispatch'] not in seen,clock)
                    seen.add(stop['dispatch'])
                    values['missingUsage']=values.get('missingUsage',0)+1
                    print('Interrupted before recorded submission',key,arm,stop['error'])
                continue
            check(requests==[folder+'request-1.json'],key)
            r=read(requests[0])
            check(r['id']==key and r['firstOnly'] and r['reuse']==rec['reuse'] and r['dispatch'] not in seen,key)
            seen.add(r['dispatch'])
            check(set(r['lessons'])<=prior and (arm=='memory' or not r['lessons']),key)
            values['history']+=int(bool(r['lessons']))
            values['tokens']+=r['usage']['tokens']
            if symptom:
                check(r['coordinated'] and not r['flow'] and not r['boundary'] and len(r['lessons'])<=1,key)
                sites=read(folder+'sites.json')
                if previous is not None:check(sites==previous,key)
                previous=sites
                values['located']=values.get('located',0)+int(expected<={s['path'] for s in sites})
                # Private identity comparison only after submission. A shared file
                # may contain hundreds of declarations and hide a retrieval miss.
                declarations={(s['path'],s['name']) for s in sites}
                hit=all((g['path'],g['api']) in declarations for g in ref['groups'])
                values['declarationHits']=values.get('declarationHits',0)+int(hit)
                if not hit:print('Target declaration absent',key,arm)
            if rec['status']!=0:
                print('Incomplete',key,arm)
                continue
            sites=read(folder+'sites.json')
            if arm=='cold':previous=sites
            elif previous is not None:check(sites==previous,key)
            # AgentHost can finish its IPC turn normally after rejecting an edit.
            # Count the metered attempt above, never a scored run or a paired win.
            rejected=folder+'invalid-1.json'
            if rejected in hashes:
                check(folder+'run.json' not in hashes and
                      root+'policy-store/active/repository-repair.json' not in hashes,key)
                reason=read(rejected)['error']
                check(isinstance(reason,str) and reason.strip(),key)
                values['rejected']=values.get('rejected',0)+1
                print('Rejected',key,arm,reason)
                continue
            if journal and failed in hashes:continue
            run=read(folder+'run.json')
            check(run['bills']==[r['usage']['tokens']] and 0<r['modelSeconds']<=run['seconds']<=rec['seconds']<=420,key)
            v=run['validation']
            prefix=folder+v['id']+'/'
            check(v['baseCommit']==t['Plan']['BaseCommit'] and v==read(prefix+'result.json'),key)
            diff=prefix+'candidate.diff'
            check(hashes[diff].upper()==v['patchHash'],key)
            edited={line[6:] for line in z.read(diff).decode().splitlines() if line.startswith('+++ b/')}
            check(edited<={s['path'] for s in sites},key)
            values['exactFiles']+=int(edited==expected)
            if len(v['checks'])!=2:
                check(v['outcome']!=0 and root+'policy-store/active/repository-repair.json' not in hashes,key)
                print('Unscored',key,arm,v['reason'])
                continue
            base,after=[read(prefix+phase+'-behavior.json') for phase in ['baseline','candidate']]
            check(base['exitCode']==10 and json.loads(base['output'])==ref['before'],key)
            if after['exitCode'] not in (0,10):
                check(v['outcome']!=0 and root+'policy-store/active/repository-repair.json' not in hashes,key)
                values['unscoredChecks']=values.get('unscoredChecks',0)+len(ref['before'])
                print('Unscored checker exit',key,arm,after['exitCode'])
                continue
            bits=json.loads(after['output'])
            check(len(bits)==len(ref['before']) and all(type(x)==bool for x in bits),key)
            check((v['outcome']==0)==all(bits) and after['exitCode']==(0 if all(bits) else 10),key)
            values['passed']+=int(all(bits))
            values['checks']+=sum(bits)
            values['total']+=len(bits)
            values['complete']+=1
            pairs.setdefault((section,key),{})[arm]=(bits,bool(r['lessons']))
    for section in ['development','held','transfer']:
        rows=[row for (group,key),row in pairs.items() if section==group and len(row)==2]
        if not rows:continue
        wins=losses=priorWins=priorLosses=lost=0
        for row in rows:
            a,_=row['cold']
            b,used=row['memory']
            win=all(b) and not all(a)
            loss=all(a) and not all(b)
            wins+=win
            losses+=loss
            priorWins+=win and used
            priorLosses+=loss and used
            lost+=sum(x and not y for x,y in zip(a,b))
        print(section,'fully scored pairs',len(rows),'wins/losses',wins,losses,
              'with retrieved history',priorWins,priorLosses,'lost checks',lost)
    for group,values in metrics.items():print(*group,values)
    print('Unique dispatches',len(seen),'active policy recorded',root+'policy-store/active/repository-repair.json' in hashes)

if __name__=='__main__':
    path=Path(sys.argv[1])
    check(sha(path.read_bytes())==sys.argv[2].lower(),'unexpected archive')
    with ZipFile(path) as z:audit(z)
