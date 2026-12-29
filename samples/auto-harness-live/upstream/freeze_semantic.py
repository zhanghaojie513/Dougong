"""Build a sealed upstream manifest with local vectors and independent preflight checks."""
import hashlib,json,subprocess,sys
from pathlib import Path
import freeze
from verify import here
import cases25,cases26,cases27,cases28,cases29,cases30,cases31,cases32,cases33

def enrich(d,smoke):
    manifest=d/'batch.json'
    batch=json.loads(manifest.read_bytes())
    texts=list(dict.fromkeys([t['Problem'] for t in batch['Tasks']]+[h['Summary'] for h in batch['Experience']]))
    embedded=json.loads(subprocess.check_output(['swift',here/'embed.swift'],input=json.dumps(texts).encode()))
    embedded['Vectors']={hashlib.sha256(t.encode()).hexdigest().upper():v for t,v in zip(texts,embedded['Vectors'],strict=True)}
    batch['Semantics']=embedded
    refs=json.loads((d/'reference.json').read_bytes())
    for task,args in zip(batch['Tasks'],smoke,strict=True):
        g,=refs[task['Id']]['groups']
        if args in g['args']:raise ValueError('Overlapping smoke input')
        test=freeze.group(g['repo'],g['fix'],g['api'],[args],g.get('after_api'),g.get('public_api'))
        if test['bits']!=[True] or str(test['before'][0]).startswith('!'):raise ValueError(task['Id'])
        public=dict(repo=g['repo'],path=g['path'],api=g['api'],args=[args],expected=test['before'])
        if 'public_api' in g:public['public_api']=g['public_api']
        def command(name,*extra):
            return dict(Name=name,Executable=str(Path(sys.executable).resolve()),TimeoutSeconds=15,
                Arguments=['-IB',str(here/'preflight.py'),name,*extra])
        task['Plan']['PreflightChecks']=[command('syntax'),command('smoke',json.dumps(public))]
    manifest.write_text(json.dumps(batch,indent=2))

if __name__=='__main__':
    number=sys.argv[1] if len(sys.argv)>1 else '25'
    module=__import__(f'cases{number}') if number in ('34','35','36','37','38','39') else {'25':cases25,'26':cases26,'27':cases27,'28':cases28,'29':cases29,'30':cases30,'31':cases31,'32':cases32,'33':cases33}[number]
    folder=freeze.root/('study-'+number)
    freeze.cases=module.cases
    freeze.freeze(folder)
    enrich(folder,module.smoke)
    if hasattr(module,'neighbors'):
        from freeze_neighbors import attach
        attach(folder,module.neighbors)
