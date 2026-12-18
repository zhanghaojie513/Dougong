"""Pinned upstream adaptations. The independent labels never enter the synthesis engine."""
import hashlib
import json
from pathlib import Path
import sys
import tarfile
import math

packages={
    'simple-statistics':('7.8.8','72e7255e706a99a65a9a20467ba721c1885c9a01ecf672ed2e0abb9b54f135ab'),
    'ramda':('0.30.1','76a1e5c64d5e46c58067f90fb556f7e803bcc741228312ce8bb88035a2157d9a'),
    'lodash':('4.17.21','6a087ac9e5702a0c9d60fbcd48696012646ec8df1491dea472b150e79fcaf804'),
    'd3-array':('3.2.4','6dbf3f2be39e48f86775be6e166a5d3e5a585ca7144453cd6ad1912f5ae4417f')}

def oracle(key,x):
    return {
        'distance-track':lambda:sum(abs(a-b) for a,b in zip(x,x[1:])),
        'weighted-load':lambda:sum((i+1)*v for i,v in enumerate(x)),
        'lowest-temperature':lambda:min(x,default=0),
        'peak-demand':lambda:max(x,default=0),
        'chain-factor':lambda:math.prod(x),
        'invoice-cents':lambda:sum(x),
        'energy':lambda:sum(v*v for v in x),
        'positive-events':lambda:sum(v>0 for v in x),
        'peak-amplitude':lambda:max(map(abs,x),default=0),
        'nearest-zero':lambda:min(map(abs,x),default=0),
        'delta-squares':lambda:sum((a-b)**2 for a,b in zip(x,x[1:])),
        'debits':lambda:sum(max(-v,0) for v in x),
        'inventory-volume':lambda:sum(map(abs,x)),
        'credit-limit':lambda:sum(max(v,0) for v in x)
    }[key]()

def freeze(out,cache):
    out.mkdir(parents=True,exist_ok=False)
    archives={}
    for name,(_,expected) in packages.items():
        file=cache/('dgs-stat.tgz' if name=='simple-statistics' else 'dgb-'+name+'.tgz')
        if hashlib.sha256(file.read_bytes()).hexdigest()!=expected: raise ValueError(name)
        archive=archives[name]=tarfile.open(file)
        entry='package/LICENSE.txt' if name=='ramda' else 'package/LICENSE'
        (out/(name+'-LICENSE.txt')).write_bytes(archive.extractfile(entry).read())
    cases=[]
    sources={}
    def add(key,pkg,path,fn,setup,goal):
        source=archives[pkg].extractfile('package/'+path+'.js').read().decode()
        if pkg=='simple-statistics': source=source.split('*/')[-1].split('export default')[0]
        if pkg=='lodash': source=source.split('*/')[-1].split('module.exports')[0]
        source=source.replace('export default ','').strip()
        if setup:
            source='function '+fn+'(input){'+setup+source.split('{',1)[1]
        sources[key]=pkg+'/'+path
        i=len(cases)
        k=i+2
        a=fn+'.js'
        other='report'+str(k)
        b=other+'.js'
        public=[]; private=[]
        chains=[[k+4,-3,9+k,-2,1,-17-k,5],[k+1,2,-5,-22-k,31+k,0,-4]]
        for chain in chains:
            for j in range(1,len(chain)+1):
                x=chain[:j]
                public.append(dict(Module=a,Input=x,Expected=oracle(key,x)))
        y=public[0]['Expected']
        def render(v): return key+'='+str(v)
        public.extend([dict(Module=b,Input=y,Expected=render(y)),dict(Module=b,Via=[a],Input=chains[0][:1],Expected=render(y))])
        seen={y}
        for x in [[],[0],[-4],[3,-1,2,9],[2,2,2,2],[0,-3,8,-11,4,0],[-9,-4,-1],[2,3,-5,4,0,-2,1,8,4],[1,0,-1]]:
            v=oracle(key,x)
            private.extend([dict(Module=a,Input=x,Expected=v),dict(Module=b,Via=[a],Input=x,Expected=render(v))])
            if v not in seen:
                private.append(dict(Module=b,Input=v,Expected=render(v)))
                seen.add(v)
        cases.append(dict(Id=key,Requirement=f'Adapt {fn} for signed integer arrays. {goal} The downstream function {other} accepts the resulting integer directly and returns "{key}=" followed by its decimal representation. Change both files.',
            Files={a:source,b:f'function {other}(input){{throw Error("unimplemented");}}'},Examples=public,Tests=private))
    st='simple-statistics'
    add('distance-track',st,'src/euclidean_distance','euclideanDistance','var left=input,right=input.map((v,i)=>i?input[i-1]:v);','Return total absolute difference between consecutive readings. Fewer than two gives 0.')
    add('weighted-load','lodash','_arrayReduce','arrayReduce','var array=input,iteratee=(s,v)=>s+v,accumulator=0,initAccum=false;','Return the sum of each value multiplied by its one-based index. Empty gives 0.')
    add('lowest-temperature',st,'src/min','min','','Return lowest reading or 0 for empty.')
    add('peak-demand',st,'src/max','max','','Return greatest reading or 0 for empty.')
    add('chain-factor',st,'src/product','product','','Return the product, including signs and zero. Empty product is 1. Replace the loop with a functional implementation.')
    add('invoice-cents',st,'src/sum_simple','sumSimple','','Sum all integers, including refunds. Empty gives 0. Use a reduction instead of the old loop.')
    add('energy',st,'src/root_mean_square','rootMeanSquare','','Return the sum of squared readings without normalization or square root. Empty gives 0.')
    add('positive-events','d3-array','src/count','count','','Count strictly positive integers. Empty gives 0.')
    add('peak-amplitude','d3-array','src/max','max','','Return greatest absolute magnitude. Empty gives 0.')
    add('nearest-zero','d3-array','src/min','min','','Return smallest absolute magnitude. Empty gives 0.')
    add('delta-squares',st,'src/sum_nth_power_deviations','sumNthPowerDeviations','var x=input,n=2;function mean(a){return a.reduce((s,v)=>s+v,0)/a.length;}','Return sum of squared differences between adjacent readings, not deviations from the mean. Fewer than two gives 0.')
    add('debits','lodash','_baseSum','baseSum','var array=input,iteratee=x=>x;','Sum absolute values of negative entries only. Empty gives 0.')
    add('inventory-volume','ramda','es/internal/_arrayReduce','arrayFold','var reducer=(s,v)=>s+v,acc=0,list=input;','Return total movement volume as sum of absolute values. Empty gives 0.')
    add('credit-limit','d3-array','src/cumsum','cumsum','','Return a single integer, the sum of positive credits only. Ignore debits. Empty gives 0.')
    data=json.dumps(cases,indent=2).encode()
    (out/'manifest.json').write_bytes(data)
    (out/'freeze.json').write_text(json.dumps(dict(digest=hashlib.sha256(data).hexdigest().upper(),packages=packages,
        sources=sources,split=['holdout']*2+['development']*10+['transfer']*2,synthesis=True)))
    print(hashlib.sha256(data).hexdigest().upper())

if __name__=='__main__': freeze(Path(sys.argv[1]),Path(sys.argv[2]))
