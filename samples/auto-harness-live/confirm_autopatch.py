"""Fresh downstream control using the accepted multi-example operator, frozen before dispatch."""
import sys,os,fcntl,concurrent.futures
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent/'autopatch'))
import run as h

def main(action):
    h.require(action in ('seal','run','audit'),'action')
    tasks=h.read(Path(__file__).with_name('confirmation.json'))
    h.require(len(tasks)==12 and len({t[0] for t in h.tasks+tasks})==45,'overlap')
    h.tasks.extend(tasks)
    h.run=h.root/'confirmation'
    h.run.mkdir(exist_ok=True)
    h.cli=h.root/'abstract-cli'/h.cli.name
    learned=h.root/'abstract'
    with (h.run/'lock').open('a') as lock,concurrent.futures.ThreadPoolExecutor(3) as pool:
        fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
        def load(t):return h.materialize(t)[1]
        refs=list(pool.map(load,tasks))
        banks=[]
        report=h.read(learned/'report.json')
        for end,wave in zip((5,10,15),report['waves'],strict=True):
            op=h.read(learned/f'learn-{end}.json')['response']['text'].strip()
            if op.startswith('```') and op.endswith('```'):op=op.partition('\n')[2][:-3].strip()
            h.require(h.sha(op.encode())==wave['operator'],'operator drift')
            banks.append([(end-1,op)] if wave['accepted'] else [])
        h.pin(h.run/'seal.json',dict(script=h.sha(Path(__file__).read_bytes()),runtime=h.frozen(),
            refs=refs,tasks=tasks,learning=h.sha(h.encode(report))),action=='seal')
        if action=='seal':return
        live=action=='run'
        rows=[]
        for k in (0,4,8):
            stage=list(pool.map(lambda i:h.trial(i+33,0,refs[i],banks,live)[0],range(k,k+4)))
            rows.extend(stage)
            print(k,h.total(stage),flush=True)
        h.pin(h.run/'report.json',dict(rows=rows,total=h.total(rows)),live)
        print(h.total(rows))
if __name__=='__main__':
    os.umask(0o077)
    main(sys.argv[1])
