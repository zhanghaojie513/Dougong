"""Study 32. Same isolated AgentHost for all arms. No retries or held requests."""
import fcntl, json, os, subprocess, sys
from pathlib import Path
from run_paired import attempt, sha, verify
from check_paired import check

here = Path(__file__).resolve().parent
base = Path('artifacts/upstream').resolve()
study = base/'study-32'
root = Path((base/'hostpath32').read_text().strip()).resolve()
binary = root/'host/src/DougongDesktop.AgentHost/bin/Release/net11.0'
host = binary/'DougongDesktop.AgentHost.dll'
seal = study/'seal.json'
orders = ('csa','sac','acs','asc','cas','sca')
arms = dict(c='cold',s='summary',a='strategy')

def files():
    return [study/n for n in ('batch.json','reference.json','training.json','preview.json')] + [
        root/'host/src/DougongDesktop.Framework/ChatEvolution.cs',
        root/'sdk/src/Dougong.Evolution/RepositoryRepair.cs', *binary.glob('*.dll'),
        *here.joinpath('upstream').glob('*.*'), Path(__file__).resolve(),
        *(here/n for n in ('run_paired.py','check_paired.py','verify_coverage.py','verify_upstream_sources.py'))]

def freeze():
    with seal.open('x') as f:
        json.dump({str(p):sha(p) for p in files()},f,indent=2)
    print('seal',sha(seal),flush=True)
    check(study,sha(seal))
    (study/'offline.ok').write_text(sha(seal))

def run(home,batch,key,order):
    cfg=json.loads((Path.home()/'.dougong-desktop/provider-config.json').read_bytes())
    if cfg['model']!='glm-5.3-flash' or cfg['protocol']!='anthropic' or not cfg['apiKey']:
        raise ValueError('Provider changed')
    pin=sha(batch).upper()
    for code in order:
        arm=arms[code]
        workspace=home/arm
        (workspace/'wall').mkdir(parents=True,exist_ok=True)
        env=dict(os.environ,HOME=str(workspace),DOTNET_CLI_HOME=str(workspace),
            DOUGONG_SESSION_DIR=str(workspace/'.dougong-desktop/sessions'),DOUGONG_PROVIDER_MODEL=cfg['model'],
            DOUGONG_PROVIDER_PROTOCOL=cfg['protocol'],DOUGONG_PROVIDER_BASE=cfg['baseUrl'],
            DOUGONG_PROVIDER_KEY=cfg['apiKey'],DOUGONG_CHAT_QUALITY='1',DOUGONG_REPOSITORY_BATCH=str(batch),
            DOUGONG_REPOSITORY_SHA256=pin,DOUGONG_HARNESS_CAPTURE='1',DOUGONG_ABLATION_ARM=arm)
        if {str(p):sha(p) for p in files()}!=json.loads(seal.read_bytes()) or sha(batch).upper()!=pin:
            raise ValueError('Frozen input drift')
        print(arm,flush=True)
        attempt(workspace,host,env,pin,key,arm!='cold')

if __name__=='__main__':
    os.umask(0o077)
    with (base/'study-32.scheduler.lock').open('a') as lock:
        fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
        if sys.argv[1]=='seal':
            freeze()
        else:
            if sha(seal)!=sys.argv[1] or (study/'offline.ok').read_text()!=sys.argv[1]:
                raise ValueError('Unverified cohort')
            verify(study)
            for i in range(10):
                run(study,study/'batch.json',f'issue-{i+1}',orders[i%6])
