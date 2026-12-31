"""Public, network-free verification of study arithmetic and receipt links."""
from cascade import *
from challenge import mutations

def audit(report,extra):
    seen=set()
    check(len(report['fixtures'])==len(tasks)==16 and len({t['repo'] for t in tasks})==16,'fixture count')
    for i,(t,b,f) in enumerate(zip(tasks,read(here/'blind.json'),report['fixtures'],strict=True)):
        check(t['repo']==b['repo']==f['repo'] and t['base']==f['base'] and b['fix']==f['fix'],'source')
        check(f['old'].startswith('01') and len(f['fixed'])==len(f['old'])==10,'historical checks')
        check(extra['stress'][i]['inputs']==len(mutations(t)),'mutations')
    for m,item in enumerate(report['results']):
        check(item['model']==models[m] and len(item['waves'])==3,'model')
        rows=item['rows'];train=item['training']
        check([r['index'] for r in train]==list(range(6)),'training')
        check([(r['index'],r['rep']) for r in rows]==[(i,j) for i in range(6,16) for j in range(2)],'holdout')
        obs=item['observations']
        def passed(i,h):
            if h is None:return False
            bits=obs[f'{i}-{h}']
            check(len(bits)==10 and set(bits)<=set('01x'),'bitmap')
            return bits=='1'*10
        for r in train+rows:
            b=r['bill']
            check(b['key']==f"{m}-{r.get('rep',0)}-{r['index']:02}" and b['dispatch'] not in seen,'intent')
            seen.add(b['dispatch'])
        for r in train:
            check(r['passed']==passed(r['index'],r['patch']),'dev result')
        for k,wave in enumerate(item['waves'],1):
            for rule in wave:
                ids=rule['support']
                check(rule['origin'] in ids and len(ids)==len(set(ids)) and min(ids)>=0 and max(ids)<2*k,'support')
                check(rule['durable']==(len(ids)>=2),'retention')
                for i in ids:
                    a=rule['replay'][str(i)]
                    check(a['passed']==passed(i,a['patch']),'support result')
        for r in rows:
            check(set(r['bank'])<=set(arms[1:]),'unknown arm')
            check(all(any(t['accepted'] and t['patch']==h for t in r['trials']) for h in r['bank'].values()),'unverified hit')
            check(r['marks']=={a:passed(r['index'],r['bank'].get(a,r['direct'])) for a in arms},'score')
        check(encode(verdict(rows,train))==encode(item['summary']),'verdict')
        for arm in arms:
            approved=[r for r in rows if arm in r['bank'] or r['accepted']]
            check(item['release'][arm]==dict(approved=len(approved),correct=sum(r['marks'][arm] for r in approved),
                hits=sum(arm in r['bank'] for r in rows)),'release')
        raw=json.loads(encode(item))
        for name in ('summary','release','observations'):del raw[name]
        for r in raw['training']:del r['passed']
        for r in raw['rows']:del r['marks']
        for wave in raw['waves']:
            for e in wave:del e['replay']
        check(sha(encode(raw))==report['decisions'][m],'selection')
    check(len(seen)==52 and extra['cascade']==summary(report),'routing')

if __name__=='__main__':
    for n,h in read(archive/'receipts.json')['public'].items():check(sha((archive/n).read_bytes())==h,n)
    audit(read(archive/'report.json'),read(archive/'extra.json'))
    print('OK: 16 repositories, 52 dispatches, 2 models')
