"""Run the SDK gate over both scored cohorts, with one shared development charge."""
from pathlib import Path
import sys
sys.path.insert(0,str(Path(__file__).resolve().parent/'business47'))
from audit47 import combined
from common47 import *

def gate():
    results=combined()
    pin(report/'combined.json',results,False)
    projects=[f['repo'] for f in results['by_repo']]
    check(all(f['valid'] for f in results['by_repo']),'unscorable transfer project')
    dev=[t['repo'] for t in read(home/'tasks.json')[:6]]
    rows={}
    for name,supp,offset in [('report','supplement',0),('confirmation','supplement2',7)]:
        data=read(report/(name+'.json'))
        scores=read(report/(supp+'.json'))['scores']
        def key(r):return (r['index']-6+offset,r['generation'],r['repeat'])
        updates={key(r):r['passed'] for r in scores}
        for r in data['held']:
            rows[key(r)]=(updates.get(key(r),r['passed']),r['bills'])
    binary=home.parent/'bin/Release/net11.0/auto-harness-live.dll'
    output={}
    for g in range(1,4):
        decisions={}
        for unit in ('tokens','seconds'):
            def cost(bills):
                return sum(b[unit] for b in bills) if all(b[unit] for b in bills) else None
            training=[b for row in data['train'][:2*g] for b in row['bills']]+[l['bill'] for l in data['lessons'][:g]]
            pairs=[]
            for i,repo in enumerate(projects):
                for j in range(2):
                    base,first=rows[i,0,j]
                    passed,last=rows[i,g,j]
                    pairs.append(dict(Repository=repo,Repeat=j,BaselinePassed=base,CandidatePassed=passed,
                        BaselineCost=cost(first),CandidateCost=cost(last+([] if pairs else training))))
            payload=dict(development=dev,trials=pairs,comparisons=3)
            result=json.loads(subprocess.check_output(['dotnet',binary,'repository-transfer-gate'],input=encode(payload)))
            decisions[unit]=dict(input=digest(payload),result=result)
        output[str(g)]=decisions
    return output

if __name__=='__main__':
    check(sys.argv[1:] in (['record'],['audit']),'mode')
    data=gate()
    pin(report/'sdk.json',data,sys.argv[1]=='record')
    print([r['tokens']['result'] for r in data.values()])
