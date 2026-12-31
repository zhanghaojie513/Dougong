"""Post-run accounting only. No dispatch, grading fixture, or write access to the learning store."""
import sys,json
from pathlib import Path
docs=Path(__file__).resolve().parents[2]/'docs/auto-harness-history/study-45'

def route(row,arm):
    direct=row['attempts']['direct']
    if direct['accepted']:return 'direct','provisional'
    if arm in row['attempts'] and row['attempts'][arm]['accepted']:return arm,'provisional'
    return 'direct','draft'

def analyze(data):
    refs=data['refs']
    held=data['rows'][6:]
    result={}
    for arm in ('plain','g1','g2','g3'):
        pairs=[(r,*route(r,arm)) for r in held]
        drafts=[r for r,k,status in pairs if status=='draft']
        proposed=[r['attempts'][k] for r,k,status in pairs if status=='provisional']
        baseline=[r['attempts']['direct'] for r in held]
        correct=[r['attempts'][k]['passed'] for r,k,_ in pairs]
        result[arm]=dict(provisional=len(proposed),wrong=sum(not a['passed'] for a in proposed),
            withheld=len(drafts),withheldCorrect=sum(r['marks']['direct'] for r in drafts),
            draftInclusive=sum(correct),repeats=[sum(correct[:12]),sum(correct[12:])],
            gains=sum(v and not b['passed'] for v,b in zip(correct,baseline)),
            losses=sum(not v and b['passed'] for v,b in zip(correct,baseline)))
    return dict(agreed=sum(r['agreements'] for r in refs),incorrect=sum(len(r['wrong']) for r in refs),
        retained=[dict(index=r['index'],correct=next(a['passed'] for a in r['attempts'].values()
                 if a['patch']==r['snapshots'][-1])) for r in data['rows'][:6] if r['snapshots'][-1]],
        comparison=result)

if __name__=='__main__':
    data=analyze(json.loads((docs/'report.json').read_bytes()))
    path=docs/'diagnosis.json'
    if sys.argv[1:]==['--record']:
        with path.open('x') as f:json.dump(data,f,indent=2)
    if data!=json.loads(path.read_bytes()):raise ValueError('diagnosis drift')
    print(data)
