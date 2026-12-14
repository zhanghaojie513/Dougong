"""Calibrate development gate fixture v3 against pinned controls and labelled synthetic faults."""
import argparse,hashlib,json,shutil,subprocess
from pathlib import Path
ROOT=Path(__file__).resolve().parents[3]
CORPUS=Path(__file__).resolve().parent
def sha(p):return hashlib.sha256(p.read_bytes()).hexdigest().upper()
def calibrate(out):
    assert not out.exists(),'Require fresh output directory'
    out.mkdir(parents=True)
    cat=json.loads((CORPUS/'catalog.json').read_text());t=cat['Tasks'][0]
    assert len(cat['Tasks'])==1 and t['Split']=='development'
    assert sha(CORPUS/t['Driver'])==t['DriverSha256']
    def pinned(rev,pin):
        data=subprocess.check_output(['git','show',rev+':'+pin['Path']],cwd=ROOT)
        assert hashlib.sha256(data).hexdigest().upper()==pin['Sha256'];return data.decode()
    before=pinned(t['Before'],t['TargetBefore']);fixed=pinned(t['After'],t['TargetAfter'])
    support={Path(p['Path']).name:pinned(t['SupportRevision'],p) for p in t['SupportFiles']}
    def replace(text,old,new):assert text.count(old)==1,old;return text.replace(old,new)
    mutations={
        'synthetic-private-table':(replace(fixed,'_isolated = isolated;','_isolated = true || isolated;'),'cross-instance-same-workspace'),
        'synthetic-no-path-normalization':(replace(fixed,'return Path.GetFullPath(workspace);','return workspace;'),'normalized-cross-instance'),
        'synthetic-single-entry-reclaim':(replace(fixed,'else SharedWorkspaceLocks[key] = (entry.Gate, entry.RefCount - 1);','else SharedWorkspaceLocks[key] = (entry.Gate, entry.RefCount - 1);\n                    break;'),'single-instance-multiple-workspaces-reclaimed'),
        'synthetic-wrong-serial-owner':(replace(fixed,'return new Releaser(gate);','return new Releaser(gate, _serial.CurrentCount == 0 ? _serial : null);'),'serial-lease-ownership'),
        'synthetic-eager-peer-dispose':(replace(fixed,'if (entry.RefCount <= 1) SharedWorkspaceLocks.Remove(key);','entry.Gate.Dispose();\n                    if (entry.RefCount <= 1) SharedWorkspaceLocks.Remove(key);'),'dispose-peer-while-held'),
    }
    sources={'historical-before':before,'historical-fixed':fixed,**{k:v[0] for k,v in mutations.items()}}
    plan={'Schema':'gate-v3-calibration-plan.v1','CatalogHash':sha(CORPUS/'catalog.json'),'DriverHash':t['DriverSha256'],'SourceHashes':{k:hashlib.sha256(v.encode()).hexdigest().upper() for k,v in sources.items()},'RequiredDetections':{k:v[1] for k,v in mutations.items()},'ExpectedBeforeFailures':t['ExpectedBeforeFailures'],'FixedMustPassAll':True,'ProviderCalls':0}
    (out/'manifest.json').write_text(json.dumps(plan,indent=2)+'\n')
    shutil.copy2(CORPUS/'catalog.json',out/'catalog.json');shutil.copy2(__file__,out/'calibrate.py')
    shutil.copy2(CORPUS/t['Driver'],out/'driver.cs.txt')
    rows=[]
    project='<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><TreatWarningsAsErrors>true</TreatWarningsAsErrors><IsPackable>false</IsPackable><NuGetAudit>false</NuGetAudit><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally></PropertyGroup></Project>'
    for name,source in sources.items():
        p=out/name;p.mkdir();(p/'ToolResourceGate.cs').write_text(source)
        for f,s in support.items():(p/f).write_text(s)
        (p/'Fixture.csproj').write_text(project);(p/'Directory.Build.props').write_text('<Project />\n');shutil.copy2(out/'driver.cs.txt',p/'Driver.cs')
        r=subprocess.run(['dotnet','build','Fixture.csproj','--nologo','-v','q'],cwd=p,capture_output=True,text=True,timeout=60);(p/'build.txt').write_text(r.stdout+r.stderr)
        assert r.returncode==0,(name,'build failed')
        checks={}
        for split in ['public','acceptance']:
            r=subprocess.run(['dotnet','bin/Debug/net11.0/Fixture.dll',split],cwd=p,capture_output=True,text=True,timeout=20);(p/f'{split}.txt').write_text(r.stdout+r.stderr)
            assert r.returncode==0,(name,split,'execution failed')
            checks[split]=json.loads(r.stdout)
            assert [c['Name'] for c in checks[split]]==t['Cases'][split]
        failures={split:[c['Name'] for c in v if not c['Passed']] for split,v in checks.items()}
        if name=='historical-before':passed=failures==plan['ExpectedBeforeFailures']
        elif name=='historical-fixed':passed=not any(failures.values())
        else:passed=mutations[name][1] in failures['public']+failures['acceptance']
        rows.append({'Name':name,'SourceHash':plan['SourceHashes'][name],'Failures':failures,'Passed':passed})
        (out/'report.json').write_text(json.dumps({'Schema':'gate-v3-calibration.v1','Passed':all(r['Passed'] for r in rows) and len(rows)==len(sources),'Complete':len(rows)==len(sources),'Rows':rows},indent=2)+'\n')
        print(name,passed,failures,flush=True)
    assert all(r['Passed'] for r in rows)
    print('GATE V3 CALIBRATION: 7/7; no provider calls')
if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('output',type=Path);a=p.parse_args();calibrate(a.output.resolve())
