"""Exploratory post-study induction. Never updates the primary evidence or operator bank."""
import sys, os, concurrent.futures, fcntl
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent/'autopatch'))
import run as host

def evaluate(pair):
    i,program=pair
    task=host.tasks[i]
    tree,ref=host.materialize(task)
    host.require(ref==refs[i],'fixture drift')
    for site in ref['ranked'][:4]:
        for body in host.transform(program,host.extract(tree,site),ref['public']):
            try:code=host.apply(tree,site,body)
            except (SyntaxError,ValueError,TypeError,RecursionError):continue
            if site['path']!=task[2]:continue
            if host.encode(host.probe(code,task))!=host.encode(ref['expected'][:2]):continue
            hidden=host.probe(code,task,True)
            return dict(index=i,patch=host.sha(host.encode([task[2],code])),
                passed=host.encode(hidden)==host.encode(ref['expected'][2:]))
    return dict(index=i,patch=None,passed=False)

def main(live):
    global refs
    study=host.root/'study'
    refs=host.read(study/'seal.json')['refs']
    host.run=host.root/'abstract'
    host.cli=host.root/'abstract-cli'/host.cli.name
    host.run.mkdir(exist_ok=True)
    with (host.run/'lock').open('a') as lock,concurrent.futures.ThreadPoolExecutor(4) as pool:
        fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
        host.pin(host.run/'seal.json',dict(runtime=host.frozen(),script=host.sha(Path(__file__).read_bytes()),
            primary=host.sha((study/'seal.json').read_bytes())),live)
        examples=[];previous=[];records=[];accepted=[]
        for end in (5,10,15):
            for i in range(end-5,end):
                key=f't0-{i:02}'
                row=host.read(study/(key+'-result.json'))
                if not row['marks']['retry']:continue
                h=row['choices']['retry']
                diff=(study/(key+'-'+h+'.diff')).read_bytes()
                host.require(host.sha(diff)==row['candidates'][h]['diff'],'diff')
                examples.append(dict(index=i,edit=diff.decode().splitlines()[2:],tests=refs[i]['public']))
            program,bill=host.request('learn-'+str(end),'generalize',dict(examples=examples,previous=previous[-1:]),live)
            dev=list(pool.map(evaluate,[(i,program) for i in range(end)]))
            solved=[r['index'] for r in dev if r['passed']]
            errors=[r['index'] for r in dev if r['patch'] and not r['passed']]
            previous.append(dict(program=program,solved=solved,regressions=errors))
            ok=len(solved)>=2 and not errors
            if ok:accepted.append((end,program))
            rec=dict(bill=bill,dev=dev,accepted=ok,operator=host.sha(program.encode()))
            host.pin(host.run/f'dev-{end}.json',rec,live)
            records.append(rec)
            print(end,solved,errors,ok,flush=True)
        held={str(end):list(pool.map(evaluate,[(i,p) for i in range(15,33)])) for end,p in accepted}
        host.pin(host.run/'report.json',dict(waves=records,held=held),live)
        for k,rows in held.items():print(k,[r['index'] for r in rows if r['passed']])
if __name__=='__main__':
    os.umask(0o077)
    if sys.argv[1:] not in (['run'],['audit']):raise SystemExit('run | audit')
    main(sys.argv[1]=='run')
