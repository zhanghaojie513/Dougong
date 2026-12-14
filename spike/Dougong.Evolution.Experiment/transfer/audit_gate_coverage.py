"""Optional local v3 coverage audit; never changes formal v2 scores or grades unsubmitted attempts."""
import argparse,hashlib,json,os,signal,subprocess,shutil
from pathlib import Path

def sha(p):return hashlib.sha256(p.read_bytes()).hexdigest().upper()
def execute(args,path,seconds):
    env={k:v for k,v in os.environ.items() if not any(s in k.upper() for s in ['KEY','TOKEN','SECRET'])}
    p=subprocess.Popen(args,cwd=path,stdout=subprocess.PIPE,stderr=subprocess.STDOUT,text=True,env=env,start_new_session=True)
    try:out,_=p.communicate(timeout=seconds)
    except subprocess.TimeoutExpired:
        os.killpg(p.pid,signal.SIGKILL);out,_=p.communicate();return -1,'process-timeout'
    return p.returncode,out[:16000]

def run(batch,output):
    assert not output.exists();output.mkdir(parents=True)
    report=json.loads((batch/'report.json').read_text());assert report['Complete']
    rows=[r for r in report['Trials'] if r['Task']=='workspace-gates' and r['Status'] in ['passed','task-failed']]
    results=[]
    if any(r['Status']=='passed' for r in rows):
        corpus=Path(__file__).resolve().parents[1]/'corpus-gates-v3';catalog=json.loads((corpus/'catalog.json').read_text());task=catalog['Tasks'][0];driver=corpus/task['Driver'];assert sha(driver)==task['DriverSha256']=='748A4A7450901FB1F713C328FA141EC424B44F5E7F374F2CA5EEBD8684DF69C9'
        shutil.copy2(driver,output/'driver.cs.txt')
        for r in rows:
            original=Path(r['Directory']);p=output/f"repeat-{r['Repeat']}-{r['Arm']}";p.mkdir();receipt=json.loads((original/'handoff/receipt.json').read_text());assert sha(original/'handoff/source.cs')==receipt['SourceHash']
            for name in ['ToolResourceGate.cs','IAgentTool.cs','Fixture.csproj','Directory.Build.props']:shutil.copy2(original/'sealed-submission'/name,p/name)
            assert sha(p/'ToolResourceGate.cs')==receipt['SourceHash'];shutil.copy2(driver,p/'Driver.cs')
            code,out=execute(['dotnet','build','Fixture.csproj','--nologo','-v','q'],p,60);(p/'build.txt').write_text(out)
            row={'Repeat':r['Repeat'],'Arm':r['Arm'],'SourceHash':receipt['SourceHash'],'FormalStatus':r['Status'],'BuildExit':code,'Checks':[]}
            if code==0:
                for split in ['public','acceptance']:
                    code,out=execute(['dotnet','bin/Debug/net11.0/Fixture.dll',split],p,20);(p/f'{split}.txt').write_text(out)
                    checks=json.loads(out) if code==0 else [{'Name':split+'-execution','Passed':False,'Actual':out}]
                    if code==0:assert [c['Name'] for c in checks]==task['Cases'][split]
                    row['Checks']+=checks
            row['CoverageAllPassed']=row['BuildExit']==0 and len(row['Checks'])==12 and all(c['Passed'] for c in row['Checks']);results.append(row)
    result={'Schema':'transfer-v3-coverage-audit.v1','ConditionalTrigger':'Any scored lock attempt passes frozen v2; then audit all scored lock attempts symmetrically','Triggered':bool(results),'FormalScoresChanged':False,'NewModelCalls':0,'UntouchedEvaluation':False,'Rows':results}
    (output/'report.json').write_text(json.dumps(result,ensure_ascii=False,indent=2)+'\n');print(json.dumps(result,ensure_ascii=False,indent=2))
if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('batch',type=Path);p.add_argument('output',type=Path);a=p.parse_args();run(a.batch.resolve(),a.output.resolve())
