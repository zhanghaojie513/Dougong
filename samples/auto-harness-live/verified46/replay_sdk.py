"""Additional development-only audit using trusted engine traces, with owner grouping."""
from evaluate import *

def canonical(value):
    return encode(value).decode()

def receipt(i,key,code):
    t=tasks[i]
    xs=t['public']+t['guard']
    first=execute(t,xs)
    second=json.loads(subprocess.check_output([root/'jsc'],env=env,cwd='/',
        input=program(t,xs,t['api']).encode(),timeout=5))
    r=record(i)
    check(encode(first)==encode(r['expected']),'reference drift')
    forward=execute(t,xs,code,r['libs'])
    reverse=execute(t,xs[::-1],code,r['libs'])
    check(forward and reverse,'unobservable execution')
    rows=[]
    for j,values in enumerate(zip(xs,r['old'],first,second,forward,reverse[::-1],strict=True)):
        names=['Input','Original','First','Second','Forward','Reverse']
        rows.append(dict(Protected=j>=len(t['public']),**dict(zip(names,map(canonical,values)))))
    contract=sha(encode([t,read(run/'seal.json')['files'],sha(r['libs'].encode())]))
    return dict(RuleHash=key,Repository=t['repo'],Family=t['repo'].split('/')[0].lower(),
        BaseCommit=t['base'],ContractHash=contract,PatchHash=sha(code.encode()),
        FirstEngine='V8',SecondEngine='JavaScriptCore',Witnesses=rows)

def replay(m,write):
    _,_,rules=bank(m,write)
    batches=[]
    for key,entry in rules.items():
        history=[]
        for end in range(2,7,2):
            if entry['origin']>=end:continue
            wave=[]
            for i in range(end):
                code=transfer(record(i)['code'],entry['rule'])
                if code:wave.append(receipt(i,key,code))
            check(wave,'missing support')
            history.append(wave)
        batches.append(history)
    binary=here.parent/'bin/Release/net11.0/auto-harness-live.dll'
    results=json.loads(subprocess.check_output(['dotnet',binary,'repository-evidence'],input=encode(batches),env=dict(env,PATH=os.environ['PATH'])))
    check(len(results)==sum(map(len,batches)),'incomplete SDK replay')
    data=dict(model=models[m],inputs=sha(encode(batches)),results=results)
    pin(run/f'{m}-sdk.json',data,write)
    print(models[m],len(rules),len(results),sum(x['Durable'] for x in results))
    return data

if __name__=='__main__':
    os.umask(0o077)
    check(sys.argv[1:] in (['record'],['audit']),'mode')
    pin(run/'seal.json',freeze(),False)
    for m in range(2):replay(m,sys.argv[1]=='record')
