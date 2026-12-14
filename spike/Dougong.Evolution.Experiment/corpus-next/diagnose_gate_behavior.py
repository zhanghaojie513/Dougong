"""Posthoc local probes of development submissions; never changes frozen scores or calls a provider."""
import argparse,hashlib,json,shutil,subprocess
from pathlib import Path

def sha(p):return hashlib.sha256(p.read_bytes()).hexdigest().upper()
def run(batch,output):
    assert not output.exists(),'Use a fresh output directory; prior evidence must not be overwritten'
    output.mkdir(parents=True)
    catalog=json.loads((batch/'catalog.json').read_text());task=next(t for t in catalog['Tasks'] if t['Id']=='workspace-gates')
    assert task['Split']=='development'
    driver=Path(__file__).with_name('probe_gate_behavior.cs.txt')
    shutil.copy2(driver,output/'diagnostic-driver.cs.txt');shutil.copy2(__file__,output/'diagnose_gate_behavior.py')
    inputs={'historical-before':batch/'controls/workspace-gates/before','historical-fixed':batch/'controls/workspace-gates/fixed'}
    inputs.update({f'repeat-{n}-{arm}':batch/f'workspace-gates/repeat-{n}/{arm}/sealed-submission' for n in [1,2] for arm in ['current','precommit-build']})
    rows=[]
    for name,source in inputs.items():
        p=output/name; p.mkdir()
        for f in ['ToolResourceGate.cs','IAgentTool.cs','Fixture.csproj','Directory.Build.props']:shutil.copy2(source/f,p/f)
        shutil.copy2(driver,p/'Driver.cs')
        if name.startswith('historical-'):assert sha(p/'ToolResourceGate.cs')==task['TargetBefore' if name=='historical-before' else 'TargetAfter']['Sha256']
        else:
            receipt=json.loads((source.parent/'handoff/receipt.json').read_text());assert sha(p/'ToolResourceGate.cs')==receipt['SourceHash']
        r=subprocess.run(['dotnet','build','Fixture.csproj','-c','Release','--nologo','-v','q'],cwd=p,capture_output=True,text=True,timeout=60)
        (p/'build.txt').write_text(r.stdout+r.stderr)
        row={'Name':name,'SourceHash':sha(p/'ToolResourceGate.cs'),'BuildExitCode':r.returncode,'Probes':{}}
        if not r.returncode:
            for mode in ['shared','alias','bookkeeping','serial-ownership']:
                r=subprocess.run(['dotnet','bin/Release/net11.0/Fixture.dll',mode],cwd=p,capture_output=True,text=True,timeout=10)
                (p/f'{mode}.txt').write_text(r.stdout+r.stderr)
                assert r.returncode==0,(name,mode,r.stderr)
                row['Probes'][mode]=json.loads(r.stdout)
        rows.append(row)
    result={'Schema':'gate-behavior-diagnosis.v1','PosthocDevelopmentOnly':True,'OriginalScoresUnchanged':True,'ProviderCalls':0,'DriverHash':sha(driver),'Rows':rows}
    (output/'report.json').write_text(json.dumps(result,ensure_ascii=False,indent=2)+'\n')
    print(json.dumps(result,ensure_ascii=False,indent=2))
if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('batch',type=Path);p.add_argument('output',type=Path);a=p.parse_args();run(a.batch.resolve(),a.output.resolve())
