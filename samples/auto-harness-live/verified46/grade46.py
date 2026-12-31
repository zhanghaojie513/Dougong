"""Commit both decision logs before consulting the held-out tests or historical fixes."""
import live as dispatcher
from evaluate import *

archive=here.parents[2]/'docs/auto-harness-history/study-46'
arms=['direct','g1','g2','g3','durable1','durable2','durable3']

def integrity():
    pin(run/'seal.json',freeze(),False)
    keys=set()
    for m in range(2):
        for rep in range(2):
            for i in range(6*rep,16):
                obj=dispatcher.dispatch(i,rep,m,False)
                keys.add(obj['intent']['dispatch'])
    check(len(keys)==len(list(run.glob('*.start')))==52,'dispatch count')

def bitmap(actual,expected):
    if type(actual)!=list or len(actual)!=len(expected):return 'x'*len(expected)
    return ''.join('1' if encode(a)==encode(b) else '0' for a,b in zip(actual,expected))

def reference(pair):
    i,b=pair
    t=tasks[i]
    check(t['repo']==b['repo'],'order')
    repo=root/'repos'/t['repo'].replace('/','--')
    parent=subprocess.check_output(['git','-C',repo,'rev-parse',b['fix']+'^']).decode().strip()
    check(parent==t['base'],t['repo'])
    xs=t['public']+t['guard']+b['private']
    check(len(xs)==len(set(map(encode,xs)))==10,t['repo'])
    expected=oracle(t,xs)
    check(encode(expected[:6])==encode(record(i)['expected']),'reference drift')
    code=source(t,b['fix'])
    old=bitmap(execute(t,xs,record(i)['code'],record(i)['libs']),expected)
    fixed=bitmap(execute(t,xs,code,bundle(code)),expected)
    check(old[:6]==''.join(str(int(v)) for v in record(i)['bits']),'parent drift')
    return xs,expected,dict(repo=t['repo'],base=parent,fix=b['fix'],old=old,fixed=fixed,truth=sha(encode(expected)))

def score(m,item,patches,refs):
    observations={}
    def test(i,h):
        if h is None:return False
        key=f'{i}-{h}'
        if key not in observations:
            code=patches[i,h]
            check(sha(code.encode())==h,'patch binding')
            xs,expected,_=refs[i]
            observations[key]=bitmap(execute(tasks[i],xs,code,record(i)['libs']),expected)
        return observations[key]=='1'*10
    for row in item['training']:
        i=row['index']
        if row['patch']:patches[i,row['patch']]=direct(i,0,m)[0]
        row['passed']=test(i,row['patch'])
    rules=read(run/f'{m}-wave-4.json')['rules']
    for wave in item['waves']:
        for entry in wave:
            entry['replay']={}
            for i in entry['support']:
                code=transfer(record(i)['code'],rules[entry['id']]['rule'])
                h=sha(code.encode())
                patches[i,h]=code
                entry['replay'][str(i)]=dict(patch=h,passed=test(i,h))
    for row in item['rows']:
        row['marks']={arm:test(row['index'],row['bank'].get(arm,row['direct'])) for arm in arms}
    item['observations']=observations
    item['summary']=verdict(item['rows'],item['training'])
    item['release']={}
    for arm in arms:
        approved=[r for r in item['rows'] if arm in r['bank'] or r['accepted']]
        item['release'][arm]=dict(approved=len(approved),correct=sum(r['marks'][arm] for r in approved),
            hits=sum(arm in r['bank'] for r in item['rows']))
    return item

def main(write):
    integrity()
    pairs=[decide(m,write) for m in range(2)]
    lock=[sha(encode(item)) for item,_ in pairs]
    pin(run/'decisions.json',lock,write)
    with concurrent.futures.ThreadPoolExecutor(4) as pool:
        refs=list(pool.map(reference,enumerate(read(here/'blind.json'))))
    check(len(refs)==16,'references')
    report=dict(seal=sha((run/'seal.json').read_bytes()),decisions=lock,fixtures=[r[2] for r in refs],
        results=[score(m,item,patches,refs) for m,(item,patches) in enumerate(pairs)])
    pin(run/'report.json',report,write)
    path=archive/'report.json'
    if write:
        archive.mkdir(parents=True,exist_ok=True)
        if not path.exists():path.write_text(json.dumps(report,indent=2)+'\n')
    check(encode(read(path))==encode(report),'archive')
    for r in report['results']:print(r['model'],r['summary'],r['release'])

if __name__=='__main__':
    os.umask(0o077)
    check(sys.argv[1:] in (['record'],['audit']),'mode')
    main(sys.argv[1]=='record')
