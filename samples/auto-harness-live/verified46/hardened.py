"""Post-study SDK admission replay. Only development inputs and engine observations are used."""
from challenge import mutations
from replay_sdk import *

def expanded(i,key,code):
    original=receipt(i,key,code)
    t=tasks[i]
    xs=t['public']+t['guard']+mutations(t)
    first=execute(t,xs)
    second=json.loads(subprocess.check_output([root/'jsc'],env=env,cwd='/',
        input=program(t,xs,t['api']).encode(),timeout=5))
    r=record(i)
    old=execute(t,xs,r['code'],r['libs'])
    fw=execute(t,xs,code,r['libs'])
    rv=execute(t,xs[::-1],code,r['libs'])
    check(first and second and old and fw and rv,'incomplete execution')
    rows=[]
    for j,values in enumerate(zip(xs,old,first,second,fw,rv[::-1],strict=True)):
        names=['Input','Original','First','Second','Forward','Reverse']
        rows.append(dict(Protected=j>=len(t['public']),**dict(zip(names,map(canonical,values)))))
    return [original,dict(original,ContractHash=sha(encode([original['ContractHash'],xs])),Witnesses=rows)]

def admission(m):
    _,_,rules=bank(m,False)
    batches=[]
    for key,entry in rules.items():
        pairs=[expanded(i,key,code) for i in range(6)
               if (code:=transfer(record(i)['code'],entry['rule']))]
        check(pairs,'missing support')
        batches.append([[p[0] for p in pairs],[row for p in pairs for row in p]])
    binary=here.parent/'bin/Release/net11.0/auto-harness-live.dll'
    result=json.loads(subprocess.check_output(['dotnet',binary,'repository-evidence'],input=encode(batches),
        env=dict(env,PATH=os.environ['PATH'])))
    check(len(result)==2*len(batches),'incomplete decisions')
    return dict(model=models[m],digest=sha(encode(batches)),decisions=result,
        admitted=[row['RuleHash'] for row in result[1::2] if row['Durable']],
        quarantined=[row['RuleHash'] for row in result[1::2] if row['Quarantined']])

if __name__=='__main__':
    check(sys.argv[1:] in (['record'],['audit']),'mode')
    pin(run/'seal.json',freeze(),False)
    results=[admission(m) for m in range(2)]
    path=here.parents[2]/'docs/auto-harness-history/study-46/admission.json'
    pin(path,results,sys.argv[1]=='record')
    for r in results:print(r['model'],len(r['admitted']),len(r['quarantined']))
