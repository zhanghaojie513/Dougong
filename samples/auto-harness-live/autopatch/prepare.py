from environment import *
from workspace import index,locate,extract
import concurrent.futures
tasks=json.loads((here/'tasks.json').read_bytes())
def materialize(task):
    name,commit,path,fn,kind,pos,line,args,*target=task
    local=repo(name)
    if not local.exists():subprocess.run(['git','clone','--no-checkout','https://github.com/'+name+'.git',local],check=True)
    if git(local,'remote','get-url','origin').decode().strip()!='https://github.com/'+name+'.git':raise ValueError(name)
    fixed=git(local,'show',commit+':'+path).decode()
    base=git(local,'rev-parse',commit+('^' if kind=='history' else '')).decode().strip()
    if kind=='history':overlay={}
    else:
        lines=fixed.splitlines(True);lines[pos]=line
        overlay={path:''.join(lines)}
    indexed=index(local,base,overlay)
    broken=indexed[0][path]
    a,b=sandbox('probe.py',[(s,fn,args,path) for s in (broken,fixed)])
    if not a or not b or not all(x[0] for x in a+b):raise ValueError(name)
    bits=[encode(x[0])==encode(y[0]) for x,y in zip(a,b,strict=True)]
    if bits[:2]!=[False,True] or all(bits[2:]) or not any(bits[2:]) or len(set(map(encode,args)))!=len(args):
        raise ValueError((name,bits))
    # The same two public tests drive localization in all arms. Private tests only score.
    ranked=locate(indexed,[(bits[j],a[j][1]) for j in range(2)])
    rank=next((j+1 for j,t in enumerate(ranked) if t['name']==(target or [fn])[0] and t['path']==path),None)
    public=[dict(args=x,actual=y[0],expected=z[0]) for x,y,z in zip(args[:2],a[:2],b[:2])]
    meta=dict(repo=name,commit=commit,base=base,kind=kind,index=indexed[2],rank=rank,ranked=ranked,
        before=bits,expected=[x[0] for x in b],public=public)
    return indexed,meta
def prepare(t):
    meta=materialize(t)[1]
    print(t[0],meta['index']['files'],meta['rank'],len(meta['ranked']),flush=True)
    return meta
if __name__=='__main__':
    with concurrent.futures.ThreadPoolExecutor(4) as ex:
        records=list(ex.map(prepare,tasks))
    (root/'reference.json').write_bytes(encode(records))
