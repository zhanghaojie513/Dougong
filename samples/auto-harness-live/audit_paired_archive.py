"""Read-only offline verification. Neither imports archived code nor executes submitted patches."""
import hashlib
import json
from pathlib import Path
import sys
from zipfile import ZipFile

def require(condition, label):
    if not condition:
        raise ValueError(label)

def sha(data):
    return hashlib.sha256(data).hexdigest()

def audit(path, digest):
    require(sha(path.read_bytes()) == digest.lower(), 'unrecognized archive')
    with ZipFile(path) as z:
        def read(name):
            return json.loads(z.read(name))
        checks = read('checksums.json')
        require(len(checks)+1 == len(z.namelist()), 'unexpected entries')
        for name, h in checks.items():
            require(sha(z.read(name)) == h, name)
        root, = [p[:-len('seal.json')] for p in checks if p.endswith('/seal.json')]
        for name, h in read(root+'seal.json').items():
            require(checks[name.removeprefix('../')] == h, name)
        pin = checks[root+'batch.json'].upper()
        rows = read(root+'batch.json')['Tasks']
        refs = read(root+'reference.json')
        require(len(rows)==14 and len({t['Plan']['BaseCommit'] for t in rows})==14, 'bad split')
        if memory and 'SharedContract' in rows[0]:
            training=read(root+'training.json')
            parent=path.with_name(training['parent']+'-evidence.zip')
            require(sha(parent.read_bytes())==training['archive'],'unexpected source archive')
            with ZipFile(parent) as source:
                def original(suffix):
                    name,=[name for name in source.namelist() if name.endswith('/'+suffix)]
                    return json.loads(source.read(name))
                prior=original('batch.json')['Tasks'][:10]
                tasks={x['Id']:x for x in prior}
                repos={Path(x['Plan']['Repository']).name for x in rows}
                require(len(repos)>=3 and not repos.intersection(Path(x['Plan']['Repository']).name for x in prior),'repository overlap')
                lessons=read(root+'batch.json')['Experience']
                require(len(lessons)==len(training['selection']),'history count')
                for h,(key,contract) in zip(lessons,training['selection'].items()):
                    require(tasks[key]['Plan']['BaseCommit']==h['Commit'] and h['Summary']==contract and contract in tasks[key]['Problem'],'contract origin')
                    for role in ('baseline','candidate'):
                        v=original(key+'/'+role+'/run.json')['validation']
                        folder=key+'/'+role+'/'+v['id']+'/'
                        before=original(folder+'baseline-behavior.json')
                        after=original(folder+'candidate-behavior.json')
                        require(json.loads(before['output'])==h['Before'] and before['exitCode']==10,'source baseline')
                        require(after['exitCode']==(10 if role=='baseline' else 0) and all(json.loads(after['output']))==(role=='candidate'),'source outcome')
                        if role=='candidate':
                            require(json.loads(after['output'])==h['After'] and original(key+'/'+role+'/request-1.json')['edits'][0]['group0']==h['Change'],'source change')
            print('Verified source pairs',len(lessons),'target repositories',sorted(repos))
        policies = root+'policy-store/'
        results = {}
        seen = set()
        incomplete = set()
        for p in checks:
            if not p.endswith('/candidate/run.json'):
                continue
            prefix = p[:-len('run.json')]
            arm, batch, key = prefix.split('/')[-5:-2]
            require(batch == pin and arm in ('repository-first','repository-boundary'), p)
            candidate = arm == 'repository-boundary'
            t, = [t for t in rows if t['Id']==key]
            req, = [name for name in checks if name.startswith(prefix+'request-')]
            require(req==prefix+'request-1.json' and prefix+'started' in checks, p)
            r = read(req)
            run = read(p)
            v = run['validation']
            require(r['id']==run['id']==key and r['boundary']==candidate and r['firstOnly'], req)
            require(len(r['edits'])==1 and r['dispatch'] not in seen, req)
            seen.add(r['dispatch'])
            require(run['bills']==[r['usage']['tokens']] and run['bills'][0]>0, 'meter')
            require(0<r['modelSeconds']<=run['seconds']<=420, 'clock')
            require(v['baseCommit']==t['Plan']['BaseCommit'], 'source')
            directory = prefix+v['id']+'/'
            require(read(directory+'result.json')==v, 'validation')
            patch = directory+'candidate.diff'
            require(checks[patch].upper()==v['patchHash'], patch)
            require({line[6:] for line in z.read(patch).decode().splitlines() if line.startswith('+++ b/')}==set(t['Locations']), patch)
            if memory and not v['checks'] and v['outcome']!=0:
                require(not any(k.startswith(policies) for k in checks),'incomplete activation')
                print('Unscored checkout or verification failure',key,v['reason'])
                return
            a,b = [read(directory+part+'-behavior.json') for part in ('baseline','candidate')]
            require(not any(x['truncated'] or x['timedOut'] for x in [a,b]), 'partial output')
            before = refs[key]['before']
            if b['exitCode'] not in (0,10):
                require('timed out after' in b['output'] and v['outcome']!=0, 'unexpected checker error')
                incomplete.add((key,candidate))
                continue
            bits = json.loads(b['output'])
            require(json.loads(a['output'])==before and a['exitCode']==10, 'baseline')
            require(len(bits)==len(before) and all(type(bit)==bool for bit in bits), 'bitmap')
            require(b['exitCode']==(0 if all(bits) else 10), 'exit status')
            require((key,candidate) not in results, 'duplicate task')
            results[key,candidate] = (int(v['outcome']==0),sum(bits),sum(run['bills']),run['seconds'],r['modelSeconds'],bits,v)
        journals = [read(p) for p in checks if p.startswith(policies+'runs/') and p.endswith('/journal.json')]
        if incomplete:
            require(not journals and len(results)+len(incomplete)==24, 'incomplete holdout')
            require({(r['Id'],a) for r in rows[:12] for a in (False,True)}==set(results)|incomplete, 'unexpected holdout')
            print('Holdout stopped. Missing bitmaps',sorted(incomplete))
            print('ReviewReady counts', [sum(v[0] for k,v in results.items() if k[1]==arm) for arm in (False,True)])
            return
        count = 14 if journals else 10
        expected={(t['Id'],arm) for t in rows[:count] for arm in (False,True)}
        missing=expected-results.keys()
        if missing:
            require(not journals and not (results.keys()-expected), 'incomplete promotion')
            for key,arm in sorted(missing):
                suffix='/repository-'+('boundary' if arm else 'first')+'/'+pin+'/'+key+'/candidate/'
                prefix, = [p[:-7] for p in checks if p.endswith(suffix+'started')]
                request=read(prefix+'request-1.json')
                require(request['firstOnly'] and request['dispatch'] not in seen and prefix+'request-2.json' not in checks,'attempt')
                seen.add(request['dispatch'])
                print('Unscored submission',key,read(prefix+'invalid-1.json'))
            print('Development stopped. ReviewReady counts', [sum(v[0] for k,v in results.items() if k[1]==arm) for arm in (False,True)])
            return
        require(len(results)==2*count, 'unexpected execution count')
        for start,end in [(0,10),(10,12),(12,14)]:
            if start>=count:
                break
            arms = [[results[t['Id'],arm] for t in rows[start:end]] for arm in (False,True)]
            totals = [[sum(r[i] for r in arm) for i in range(5)] for arm in arms]
            print(start,end,totals,'probes',sum(len(r[5]) for r in arms[0]))
            if not journals:
                continue
            a,b = totals
            require(b[0]==end-start and (start!=0 or a[0]<=7), 'quality')
            require(b[2]<=1.25*a[2] and b[3]<=1.5*a[3], 'resource gate')
            for control,candidate in zip(*arms):
                require(all(candidate[5]) and all(control[5])==bool(control[0]), 'regression')
                if start==12:
                    require(candidate[2]<=1.25*control[2] and candidate[3]<=1.5*control[3], 'domain')
        if not journals:
            print('Development only. No promotion.')
            return
        active = read(policies+'active/repository-repair.json')
        parent, = [j for j in journals if not j['parentRun']]
        child, = [j for j in journals if j['parentRun']==parent['id']]
        require(len(journals)==2 and [parent['result']['outcome'],child['result']['outcome']]==[0,1], 'outcome')
        require(active['revision']==2 and active['version']==parent['result']['candidate']==child['result']['candidate'], 'activation')
        require(child['active']==active, 'transfer changed policy')
        for j,n in [(parent,24),(child,4)]:
            require(j['executions']==len(j['trials'])==n, 'trial count')
            for trial in j['trials']:
                row = results.pop((trial['taskId'],trial['version']==active['version']))
                ev = trial['result']
                require(ev['evidenceId']==row[6]['id'] and ev['metrics']['elapsedSeconds']==row[3] and ev['metrics']['usage']['tokens']==row[2], 'trial binding')
                require(ev['probePasses']==''.join('1' if b else '0' for b in row[5]), 'probe binding')
        require(not results, 'unbound evidence')
        print('Promoted',parent['id'],'transfer',child['id'],'revision',active['revision'])

if __name__=='__main__':
    audit(Path(sys.argv[1]),sys.argv[2])
