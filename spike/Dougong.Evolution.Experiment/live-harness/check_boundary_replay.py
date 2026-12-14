"""Development regression only. Never read or run the acceptance branch."""
import hashlib
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

repo = Path(__file__).resolve().parents[3]
old = repo/'artifacts/auto-harness-live/submission-batch-1/acquisition/trials'
catalog=json.loads((Path(__file__).resolve().parent.parent/'corpus-next/catalog.json').read_text())
cases=[
 ('workspace-gates','be8c18eff06a4fe3ad51bc8cbf6c9b8f','a19b9aedb7419df6bfea27278ca6441fd6279e307395f953b2e24f2d8143f7d1',
  'await Check("probe-alias",()=>Blocks(root,Path.Combine(root,"nested","segment","..",".."),true,true));'),
 ('terminal-margin','cf1c0f7a96bc435da719eccf672b48f9','f54ce5330e596e339665a0f54c71b4f0c72546329ee3d1a3d89c7b592364f9cb',
  'Check("probe-width",()=>Assert(Paint("xy",2)=="x"));')]
for name,trial,expected,probe in cases:
    task=next(x for x in catalog['Tasks'] if x['Id']==name)
    target=task['TargetBefore']['Path']
    src=old/trial/'repair/workspace'
    submitted=(src/Path(target).name).read_bytes()
    assert hashlib.sha256(submitted).hexdigest()==expected
    fixed=subprocess.check_output(['git','show',task['After']+':'+target],cwd=repo)
    assert hashlib.sha256(fixed).hexdigest().upper()==task['TargetAfter']['Sha256']
    driver=(src/'Driver.cs').read_text().split('}else if(args[0]=="acceptance")')[0]
    driver+='\n'+probe+'\n}\nConsole.WriteLine(JsonSerializer.Serialize(checks));\n'
    for arm,data in [('observed',submitted),('fixed',fixed)]:
        with TemporaryDirectory() as tmp:
            work=Path(tmp)
            for p in src.iterdir():
                if p.suffix in {'.cs','.csproj','.props'} and p.name!='Driver.cs':
                    (work/p.name).write_bytes(p.read_bytes())
            (work/Path(target).name).write_bytes(data)
            (work/'Driver.cs').write_text(driver)
            subprocess.run(['dotnet','build','--nologo','-v:q'],cwd=work,check=True,stdout=subprocess.DEVNULL,timeout=60)
            checks=json.loads(subprocess.check_output(['dotnet','bin/Debug/net11.0/Fixture.dll','public'],cwd=work,timeout=20))
            assert [c['Name'] for c in checks[:-1]]==task['Cases']['public'] and all(c['Passed'] for c in checks[:-1])
            assert checks[-1]['Name'].startswith('probe-') and checks[-1]['Passed']==(arm=='fixed')
            print(name,arm,'public passed',checks[-1])
