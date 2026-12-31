"""Secondary stress test. Never imports hidden inputs or inspects upstream commits."""
from evaluate import *

def mutations(t):
    seeds=t['public']+t['guard']
    seen=set(map(encode,seeds))
    new=[]
    for x in seeds:
        vector=isinstance(x,list)
        for j,value in enumerate(x if vector else [x]):
            if isinstance(value,str):
                values=['',value*2,value[::-1],' '+value,value+' ','😃'+value,value+'\n']
            elif type(value) in (int,float):
                values=[0,1,-1,value+1,value-1,value/2,8]
            else:values=[None,0,'']
            for other in seeds:
                if vector and len(other)>j:values.append(other[j])
                elif not vector:values.append(other)
            for v in values:
                candidate=x[:j]+[v]+x[j+1:] if vector else v
                tag=encode(candidate)
                if tag not in seen:
                    seen.add(tag)
                    new.append(candidate)
    return new[:96]

def stress(i,proposals):
    t=tasks[i]
    xs=mutations(t)
    ref=oracle(t,xs)
    r=record(i)
    old=execute(t,xs,r['code'],r['libs'])
    check(old and len(old)==len(xs),'parent')
    out={}
    for h,code in proposals.items():
        fw=execute(t,xs,code,r['libs'])
        rv=execute(t,xs[::-1],code,r['libs'])
        errors=[];regressions=[]
        for j,expected in enumerate(ref):
            if not fw or not rv or len(fw)!=len(xs) or len(rv)!=len(xs) or any(
                encode(answer)!=encode(expected) for answer in (fw[j],rv[-1-j])):
                errors.append(j)
                if encode(old[j])==encode(expected):regressions.append(j)
        out[h]=dict(errors=errors,regressions=regressions)
    return dict(inputs=len(xs),digest=sha(encode([xs,ref])),patches=out)

def main(write):
    proposals=[{} for _ in tasks]
    def add(i,code):
        if validate(i,code):proposals[i][sha(code.encode())]=code
    for m in range(2):
        item,patches=decide(m,False)
        for (i,h),code in patches.items():add(i,code)
        for i in range(6):add(i,direct(i,0,m)[0])
        for row in read(run/f'{m}-wave-4.json')['rules'].values():
            for i in range(6):add(i,transfer(record(i)['code'],row['rule']))
    with concurrent.futures.ThreadPoolExecutor(4) as pool:
        data=list(pool.map(stress,range(len(tasks)),proposals))
    pin(run/'challenge.json',data,write)
    print('generated',sum(r['inputs'] for r in data),'unique patches',sum(len(r['patches']) for r in data))

if __name__=='__main__':
    os.umask(0o077)
    check(sys.argv[1:] in (['record'],['audit']),'mode')
    pin(run/'seal.json',freeze(),False)
    main(sys.argv[1]=='record')
