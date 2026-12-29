"""Verify local frozen inputs against upstream git objects without executing any source."""
from pathlib import Path
import hashlib,json,re,subprocess,sys

def read(p):return json.loads(p.read_bytes())
def require(condition,label):
    if not condition:raise ValueError(label)
def git(r,*args):return subprocess.check_output(['git','-C',r,*args],text=True).strip()
def verify_public_scope(task, group, smoke):
    entry=group.get('public_api')
    if not isinstance(entry,str) or not re.fullmatch(r'[A-Za-z]\w*(?:\.[A-Za-z]\w*)*:[A-Za-z]\w*',entry):
        raise ValueError('Missing or private public scoring entry')
    if any(group.get(k)!=smoke.get(k) for k in ('repo','path','api','public_api')):
        raise ValueError('Smoke and behavior entries differ')
    if re.search(r'\b'+re.escape(entry.split(':')[1])+r'\b',task['Problem'],re.I):
        raise ValueError('Public identifier in symptom')
    if group.get('after_api') or group.get('preserve') or smoke.get('preserve'):
        raise ValueError('Conflicting scoring scopes')


def verify(d):
    sealed=read(d/'seal.json')
    for name in ['batch.json','training.json','reference.json']:
        file=d/name
        match,=[v for k,v in sealed.items() if Path(k).resolve()==file.resolve()]
        require(hashlib.sha256(file.read_bytes()).hexdigest()==match,name)
    tasks=read(d/'batch.json')
    refs=read(d/'reference.json')
    trained=set()
    training=read(d/'training.json')
    require(len(training)==len(tasks['Experience']),'history length')
    for g,h in zip(training,tasks['Experience']):
        r=d.parent/g['repo']
        require(git(r,'rev-parse',g['fix']+'^')==g['base'],g['api'])
        require(h['Commit']==g['fix'] and h['Before']==g['bits'] and not all(g['bits']) and all(h['After']),g['api'])
        require(git(r,'diff','-U'+str(g.get('context',0)),g['base'],g['fix'],'--',g['path'].split('/',1)[1])==h['Change'],g['api'])
        trained.add(g['fix'])
    seen={}
    for task in tasks['Tasks']:
        key=task['Id']
        plan=task['Plan']
        require(not plan['AllowedFiles'] and not task['Locations'] and task['Upstream'],key)
        if re.fullmatch(r'study-\d+',d.name) and int(d.name[6:])>=38:
            group,=refs[key]['groups']
            smoke,=[c for c in plan['PreflightChecks'] if c['Name']=='smoke']
            args=smoke['Arguments']
            require(len(args)==4 and args[2]=='smoke','Invalid smoke arguments')
            verify_public_scope(task,group,json.loads(args[3]))
        for g in refs[key]['groups']:
            r=d.parent/g['repo']
            require(git(r,'rev-parse',g['fix']+'^')==g['base'],key)
            require(git(r,'rev-parse',g['base']+'^{tree}')==git(plan['Repository'],'rev-parse',plan['BaseCommit']+':'+g['repo']),key)
            path=g['path'].split('/',1)[1]
            require(path in git(r,'diff','--name-only',g['base'],g['fix']).splitlines(),path)
            require(g['bits']==[x==y and type(x)==type(y) for x,y in zip(g['before'],g['after'])] and not all(g['bits']),key)
            require(g['fix'] not in trained and seen.setdefault(g['fix'],key)==key,key)
    current_match=re.match(r'^study-(\d+)\b',d.name)
    current_num=int(current_match.group(1)) if current_match else None
    seen_low={k.lower() for k in seen}
    for old in d.parent.glob('study-*/reference.json'):
        old_match=re.fullmatch(r'study-(\d+)',old.parent.name)
        if not old_match or (current_num is not None and int(old_match.group(1))>=current_num):continue
        for key,ref in read(old).items():
            if all(t.get('SymptomOnly') for t in tasks['Tasks']) or list(old.parent.glob('wall/'+key+'-*.start')):
                require(not any(g['fix'].lower() in seen_low for g in ref['groups']),'repeated upstream fix')
    here=str(Path(__file__).resolve().parent)
    if here not in sys.path:sys.path.insert(0,here)
    from audit_cohort_history import audit as audit_history
    overlaps=audit_history(d)
    require(not overlaps,f'repeated upstream fix in historical cases: {overlaps}')
    print('Verified source trees, training patches and disjoint targets:',len(seen))
if __name__=='__main__':verify(Path(sys.argv[1]).resolve())
