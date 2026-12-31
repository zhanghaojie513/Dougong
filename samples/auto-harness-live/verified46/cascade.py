"""Exploratory paired counterfactual. Routing uses only development verification and metering."""
from grade46 import *

def order(training):
    def rate(rows):
        if not all(r['bill']['tokens'] for r in rows):return -1
        return sum(r['accepted'] for r in rows)/sum(r['bill']['tokens'] for r in rows)
    return sorted(range(len(training)),key=lambda m:-rate(training[m]))

def plan(items):
    plans=[]
    for wave in range(1,4):
        train=[item['training'][:2*wave] for item in items]
        ranking=order(train)
        bills=[r['bill'] for batch in train for r in batch]
        selected=[]
        for rows in zip(*(item['rows'] for item in items),strict=True):
            check(len({(r['index'],r['rep']) for r in rows})==1,'alignment')
            key='g'+str(wave)
            hit=next((m for m in ranking if key in rows[m]['bank']),None)
            if hit is not None:
                selected.append([hit,key])
                continue
            choice=None
            for m in ranking:
                bills.append(rows[m]['bill'])
                if rows[m]['accepted']:
                    choice=[m,'direct']
                    break
            selected.append(choice)
        plans.append(dict(order=ranking,selected=selected,calls=len(bills),
            tokens=sum(b['tokens'] for b in bills) if all(b['tokens'] for b in bills) else None,
            seconds=math.fsum(b['seconds'] for b in bills) if all(b['seconds'] for b in bills) else None))
    return plans

def select(write):
    integrity()
    items=[decide(m,write)[0] for m in range(2)]
    pin(run/'decisions.json',[sha(encode(item)) for item in items],write)
    pin(run/'routing.json',plan(items),write)

def summary(report):
    plans=plan(report['results'])
    for p in plans:
        bits=[bool(choice and report['results'][choice[0]]['rows'][j]['marks'][choice[1]])
            for j,choice in enumerate(p['selected'])]
        p.update(rounds=[sum(bits[k::2]) for k in (0,1)],correct=sum(bits),
            approved=sum(x is not None for x in p['selected']))
    return plans

if __name__=='__main__':
    os.umask(0o077)
    check(sys.argv[1:] in (['record'],['audit']),'mode')
    select(sys.argv[1]=='record')
