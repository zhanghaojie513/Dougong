"""Additional host observations. Decorate coercion hooks uniformly for every exercised function."""
from run48 import *
watch="""const original=f;
f=function(){
 'use strict'; const args=[...arguments];
 for(const [idx,obj] of [this,...args].entries()){
   if(obj===null || typeof obj!=='object') continue;
   for(const k of ['toString','valueOf',Symbol.toPrimitive]){
     const fn=obj[k];
     if(typeof fn==='function' && Object.isExtensible(obj)){
       Object.defineProperty(obj,k,{configurable:true,value:function(...a){
         trace.push([idx,String(k)]);return Reflect.apply(fn,this,a);
       }});
     }
   }
 }
 return Reflect.apply(original,this,args);
};
"""
@lru_cache(None)
def baseline(i,hidden):
    t=dict(tasks[i],call=watch+tasks[i]['call'])
    xs=split(t)[int(hidden)]
    return t,xs,oracle(t,xs)

def inspect(i,code,hidden=False):
    t,xs,expected=baseline(i,hidden)
    for rev in (False,True):
        obs=execute(t,xs[::-1] if rev else xs,code,record(i)['libs'])
        if not obs or len(obs)!=len(xs):return 'execution failed'
        if rev:obs.reverse()
        for j,(a,b) in enumerate(zip(obs,expected)):
            if encode(a)!=encode(b):return dict(x=xs[j],actual=a,expected=b,reverse=rev)
    return None
if __name__=='__main__':
    for i in range(16):
        baseline(i,False)
    data=read(folder/'selection.json')
    for row in data['train']+data['held']:
        i=row['index']
        if not row['approved']:continue
        r,p=repair(i,row['rep'],False)
        diff=inspect(i,p[r['approved']])
        if diff:print(i,row['rep'],diff)
