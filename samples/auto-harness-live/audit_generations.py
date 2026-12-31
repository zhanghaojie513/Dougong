"""Independent public score check. --local replays raw receipts without model calls."""
import sys,json,zipfile
from pathlib import Path
from concurrent.futures import ThreadPoolExecutor
sys.path.insert(0,str(Path(__file__).resolve().parent/'generations'))
from generation_diagnosis import diagnose
from run import cases,source,execute,variants,normalized,patch,verdict,require,read,sha,digest,run,root,fixture
history=Path('docs/auto-harness-history/study-42')

def choose(row,program):
    # Independent implementation of the bounded selector.
    def key(i):
        feat=row['options'][i]['features']
        values={k.lower():v for k,v in feat.items()}
        values['both']=values['repro']*values['control']
        return tuple(values[k[1:]]*(1 if k[0]=='+' else -1) for k in program['rank'])
    return max((i for i,o in enumerate(row['options']) if o['features']['Form'] in program['forms']),key=key,default=0)

def correct(row,i):
    if i<0 or not row['options']:return 0
    bits=row['options'][i]['bits']
    return int(bool(bits) and all(bits))

def compare(rows,program):
    choices=[choose(r,program) for r in rows]
    return dict(choices=choices,marks=[correct(r,i) for r,i in zip(rows,choices,strict=True)])

def verify(report):
    rows=report['trials']
    plans=report['plans']
    require(len(rows)==36 and len(plans)==3 and len(report['rounds'])==6,'Shape')
    require(len(set(r['repo'] for r in rows[:24]))==24,'Overlap')
    for idx,r in enumerate(rows):
        case=cases[idx if idx<24 else idx-12]
        require(r['repo']==case[0] and r['repeat']==int(idx>=24),'Fixture drift')
        for i,o in enumerate(r['options']):
            f=o['features'];bits=o['bits']
            require(f['Order']==i and f['Form'] in ('original','drop','merge'),'Form')
            require(bits is None or (len(bits)==len(case[-1]) and all(type(b)==bool for b in bits)),'Outcomes')
            require([f['Repro'],f['Control']]==([int(v) for v in bits[:2]] if bits else [0,0]),'Features')
            if f['Form']=='drop':
                full,=[p for p in r['options'] if p['origin']==o['origin'] and p['features']['Form']=='original']
                expected=[int(y)-int(x) for x,y in zip(full['bits'],bits,strict=True)] if full['bits'] and bits else None
                require(o.get('effect')==expected,'Removal evidence')
    prior=None
    for g,p in enumerate(plans,1):
        require(p['seen']==4*g and p['generation']==g,'Development split')
        for c in p['candidates']:
            expected=compare(rows[:4*g],c['program'])
            require(c['marks']==expected['marks'] and c['choices']==expected['choices'],'Training score')
        if prior:require(p['candidates'][0]['digest']==prior['digest'],'Parent drift')
        prior=max(p['candidates'],key=lambda c:sum(c['marks']))
        require(prior==p['winner'],'Tournament drift')
    for i,results in enumerate(report['rounds']):
        group=rows[12+i*4:16+i*4]
        for g,p in enumerate(plans,1):
            require(compare(group,p['winner']['program'])==results['g'+str(g)],'Held selection')
        for arm in ('cold','public'):
            for n,r in enumerate(group):
                expected=0 if not r['invalid'][0] else -1
                if arm=='public':
                    expected=next((j for j,o in enumerate(r['options']) if o['features']['Form']=='original' and
                        o['features']['Repro'] and o['features']['Control']),0 if r['options'] else -1)
                require(results[arm]['choices'][n]==expected and results[arm]['marks'][n]==correct(r,expected),arm)
    bills=[b for row in rows for b in row['bills']]+[p['bill'] for p in plans]
    require(len(bills)==len(set(b['dispatch'] for b in bills))==75 and verdict(report['rounds'],bills)==report['verdict'],'Gate drift')
    print('Verified 24 repositories, 75 dispatches, 3 tournaments and 6 held rounds')

def replay(args):
    case,row,ref=args
    require(fixture(case)==ref,case[0])
    lines=source(case)[0].split('\n')
    raw=[]
    for b in row['bills']:
        data=read(run/(b['key']+'.json'))
        result=data['result']
        require(digest(result)==b['response'] and result.get('tokens')==b['tokens'] and
                data['intent']['dispatch']==b['dispatch'],b['key'])
        text=result.get('text','').strip()
        if text.startswith('```') and text.endswith('```'):text=text.partition('\n')[2][:-3]
        try:edits=normalized(json.loads(text),lines) if result.get('stop')!='length' else []
        except (ValueError,TypeError):edits=[]
        raw.append(edits)
    for (form,hunks,k,j),option in zip(variants(raw),row['options'],strict=True):
        code=patch(lines,hunks)
        require((form,k,j,sha(code.encode()))==(option['features']['Form'],option['origin'],option['removed'],option['patch']),case[0])
        # Compute the selection features with zero access to held outcomes.
        public=[execute(code,case[-2],x) for x in case[-1][:2]]
        expected=[int(digest(x)==digest(y)) for x,y in zip(public,ref['expected'][:2],strict=True)]
        require(expected==[option['features']['Repro'],option['features']['Control']],(case[0],'blind features'))
        private=[execute(code,case[-2],x) for x in case[-1][2:]]
        all_values=public+private
        bits=None if None in all_values else [digest(x)==digest(y) for x,y in zip(all_values,ref['expected'],strict=True)]
        require(bits==option['bits'],(case[0],'replay'))
    return len(row['options'])

def local(report):
    seal=read(run/'seal.json')
    require(sha((run/'seal.json').read_bytes())==report['seal'] and read(run/'report.json')==report,'Seal')
    archive=root/'receipts.zip'
    receipt=read(history/'receipts.json')
    require(sha(archive.read_bytes())==receipt['archive'],'Archive hash')
    with zipfile.ZipFile(archive) as z:
        require(z.testzip() is None and len(z.namelist())==receipt['files'],'Archive integrity')
        for name,h in seal['frozen']['files'].items():
            require(sha(z.read('frozen/'+name))==h,name)
        for key in z.namelist():
            if key.startswith('study/'):require(z.read(key)==(run/Path(key).name).read_bytes(),key)
    with ThreadPoolExecutor(4) as pool:
        count=sum(pool.map(replay,[(cases[i if i<24 else i-12],row,seal['fixtures'][i if i<24 else i-12])
                                  for i,row in enumerate(report['trials'])]))
    print('Replayed',count,'options with blinded public features')

if __name__=='__main__':
    report=read(history/'report.json')
    verify(report)
    require(diagnose(report)==read(history/'diagnosis.json'),'Diagnostic drift')
    if '--local' in sys.argv:local(report)
