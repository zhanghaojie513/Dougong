"""Supplemental scoring only. Never change the sealed model runner or send model requests."""
import grade47 as g
from common47 import *

def extended(t,rev,xs):
    code=source(t,rev)
    names={n.id for n in ast.walk(ast.parse(code)) if isinstance(n,ast.Name)}
    setup=['import numbers']
    if '_has_unpaired_surrogate_escape' in names:
        module=git(t,'show',rev+':'+t['path'])
        setup.extend(line for line in module.splitlines() if line.startswith(('_HEX_DIGITS =','_HIGH_SURROGATE_NIBBLE =','_LOW_SURROGATE_NIBBLE =')))
        setup.append(source(dict(t,name='_has_unpaired_surrogate_escape'),rev))
    if 'is_long_year' in names:
        setup.append(source(dict(t,path='pendulum/_extensions/helpers.py',name='is_long_year'),rev))
    deps=root/'deps'
    if 'NormalizeWhitespace' in names:
        setup.extend(['import sys',f'sys.path.insert(0,{str(deps)!r})','from markdown import Markdown',
                      'from markdown.preprocessors import NormalizeWhitespace'])
    exe=Path(sys.executable).resolve()
    worker=home/'worker.py'
    for p in (exe,worker,deps):check('"' not in str(p) and chr(92) not in str(p),'path')
    profile=f'(version 1)(allow default)(deny network*)(deny file-write*)(deny process-fork)(deny file-read-data (subpath "/Users") (subpath "/Volumes") (subpath "/private/var"))(allow file-read-data (subpath "{exe.parent.parent}") (subpath "{deps}") (literal "{worker}"))'
    # Load dependencies locally in a trusted historical function only. Candidates keep the original sandbox.
    import textwrap
    wrapped='def reference(*a):\n'+textwrap.indent('\n'.join(setup+[code,'return '+t['name']+'(*a)']),'    ')
    result=subprocess.check_output(['/usr/bin/sandbox-exec','-p',profile,exe,'-ISB',worker],cwd='/',
        input=encode(dict(code=wrapped,args=xs)),env={'HOME':'/var/empty','TZ':'UTC'},timeout=6)
    return json.loads(result)

def main(write):
    data,patches=g.e.main('audit')
    initial=read(report/'report.json')
    check(digest(data)==initial['selection'],'decision drift')
    refs=[]
    for t,b,f in zip(read(home/'tasks.json'),read(home/'hidden.json'),initial['fixtures'],strict=True):
        xs=t['public']+b['inputs']
        truth=extended(t,b['commit'],xs) if f['old'] is None else probe(source(t,b['commit']),xs)
        old=g.bits(probe(source(t,t['base']),xs),truth)
        check(old and old.startswith('01') and encode(truth[:2])==encode(t['expected']),'contract mismatch')
        refs.append((xs,truth))
        f.update(old=old,valid='1' in old[2:] and '0' in old[2:],reference=digest(truth))
    for row in initial['held']+initial['train']:
        i=row['index'];xs,truth=refs[i]
        code=patches.get((i,row['patch']))
        bitmap=g.bits(probe(code,xs),truth) if code else None
        row.update(bitmap=bitmap,passed=bool(initial['fixtures'][i]['valid'] and bitmap=='1'*len(xs)))
    result=dict(selection=digest(data),fixtures=initial['fixtures'],summary=g.assess(initial),
        markdown=digest({p.name:hashlib.sha256(p.read_bytes()).hexdigest() for p in sorted((root/'deps/markdown').glob('*.py'))}),
        scores=[{k:r[k] for k in ('index','generation','repeat','bitmap','passed')} for r in initial['train']+initial['held']])
    pin(report/'supplement.json',result,write)
    print(result['summary'])
    print([r['old'] for r in result['fixtures']])
def confirmation(write):
    from confirm47 import dest
    current=read(report/'confirmation.json')
    selection=read(dest/'selection.json')
    check(current['selection']==digest(selection),'confirmation drift')
    updates=[]
    for i,(t,b,f) in enumerate(zip(read(home/'confirm.json'),read(home/'private.json'),current['fixtures'],strict=True),6):
        if f['old'] is not None:continue
        xs=t['public']+b['inputs']
        ref=extended(t,b['commit'],xs)
        src=source(t,t['base'])
        old=g.bits(probe(src,xs),ref)
        check(old and old.startswith('01') and encode(ref[:2])==encode(t['expected']),'contract')
        f.update(old=old,valid='0' in old[2:] and '1' in old[2:],reference=digest(ref))
        for row in current['held']:
            if row['index']!=i:continue
            bill=row['bills'][-1]
            res=read(dest/(bill['key']+'.json'))['result']
            check(digest(res)==bill['response'],'response')
            code=candidate(src,res['text']) if row['accepted'] else None
            check((digest(code) if code else None)==row['patch'],'patch')
            bitmap=g.bits(probe(code,xs),ref) if code else None
            row.update(bitmap=bitmap,passed=bool(f['valid'] and bitmap=='1'*len(xs)))
            updates.append({k:row[k] for k in ('index','generation','repeat','bitmap','passed')})
    pin(report/'supplement2.json',dict(selection=current['selection'],fixtures=current['fixtures'],
        scores=updates,summary=g.assess(current)),write)
    print(current['fixtures'][5],g.assess(current)['arms'][3])

if __name__=='__main__':
    check(sys.argv[1:] in (['record'],['audit']),'mode')
    main(sys.argv[1]=='record')
    confirmation(sys.argv[1]=='record')
