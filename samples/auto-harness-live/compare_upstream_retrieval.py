"""Isolate the tie breaker or cross-module advice using frozen sites. No model or scoring."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('study', type=Path)
parser.add_argument('--principles', action='store_true', help='Disable only cross-module advice for comparison')
args = parser.parse_args()
study = args.study
seal = json.loads((study / 'seal.json').read_bytes())
sdk = Path('src/Dougong.Evolution')


def verified(path):
    data = path.read_bytes()
    if hashlib.sha256(data).hexdigest() != seal[str(path)]:
        raise ValueError(path)
    return data


batch = json.loads(verified(study / 'batch.json'))
pin = seal[str(study / 'batch.json')].upper()
rows = []
for t in batch['Tasks'][:10]:
    if not (study / 'wall' / (t['Id'] + '-memory.start')).exists():
        continue
    folder, = study.glob(f".dougong-desktop/auto-harness/service/*/repository-memory/{pin}/{t['Id']}/candidate")
    evidence = json.loads((folder / 'projection.json').read_bytes())['evidence']
    if (folder / 'request-1.json').exists():
        request = json.loads((folder / 'request-1.json').read_bytes())
        if request['lessons'] != evidence:
            raise ValueError(t['Id'])
    else:
        print(t['Id'], 'projection only, no recorded submission')
    sites = json.loads((folder / 'sites.json').read_bytes())
    plan = t['Plan']
    files = {s['path']: subprocess.check_output(
        ['git', '-C', plan['Repository'], 'show', plan['BaseCommit'] + ':' + s['path']]
    ).decode() for s in sites}
    rows.append(dict(id=t['Id'], problem=t['Problem'], files=files, sites=sites,
                     observed=evidence))

if not rows:
    raise ValueError('No recorded retrievals')
print('Recorded retrievals:', len(rows))
# Hold the vocabulary threshold, source and localization fixed.
with tempfile.TemporaryDirectory(dir=study.parent) as tmp:
    root = Path(tmp)
    (root / 'input.json').write_text(json.dumps(dict(rows=rows, history=batch['Experience'])))
    for enabled in (False, True):
        folder = root / ('current' if enabled else 'abstain')
        folder.mkdir()
        for src in sdk.glob('*.cs'):
            text = verified(src).decode()
            if not enabled and args.principles and src.name == 'RepositoryUpstream.cs':
                start = text.index('            if(evidence.Count==0 && history.Length>0 && sites.Length==1 &&')
                end = text.index('            foreach(var fileRows', start)
                if 'RepositoryLessonSearch.Principle(' not in text[start:end]:
                    raise ValueError('Missing principle call')
                text = text[:start] + text[end:]
            if not enabled and not args.principles and src.name == 'RepositoryLessonSearch.cs':
                start = text.index('        // A longer insertion')
                end = text.index('        return complete;', start) + len('        return complete;')
                text = text[:start] + '        return null;' + text[end:]
            (folder / src.name).write_text(text)
        (folder / 'probe.csproj').write_text(f"""
<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><OutputType>Exe</OutputType></PropertyGroup>
<ItemGroup><PackageReference Include="Jint"/>
<ProjectReference Include="{Path('src/Dougong.Agent/Dougong.Agent.csproj').resolve()}"/></ItemGroup>
</Project>""")
        (folder / 'Program.cs').write_text("""
using System.Text.Json;
using Dougong.Evolution;
var data=JsonDocument.Parse(File.ReadAllBytes(args[0])).RootElement;
var history=data.GetProperty("history").Deserialize<RepositoryLesson[]>()!;
foreach(var row in data.GetProperty("rows").EnumerateArray()){
    var sites=row.GetProperty("sites").Deserialize<RepositoryUpstream.Site[]>(JsonSerializerOptions.Web)!;
    var files=row.GetProperty("files").Deserialize<Dictionary<string,string>>()!;
    var plan=new RepositoryUpstream(sites,files,row.GetProperty("problem").GetString()!,history,true);
    var observed=row.GetProperty("observed").Deserialize<string[]>()!;
    if(!plan.Evidence.SequenceEqual(observed)){
        Console.WriteLine($"{row.GetProperty("id")} {JsonSerializer.Serialize(plan.Evidence)} -> {JsonSerializer.Serialize(observed)}");
        if(args[1]=="current")throw new Exception("Retrieval replay mismatch");
    }
}
""")
        print(folder.name, flush=True)
        subprocess.run(['dotnet', 'build', folder, '-c', 'Release', '-p:NuGetAudit=false', '-v:q'], check=True)
        subprocess.run(['dotnet', folder / 'bin/Release/net11.0/probe.dll', root / 'input.json', folder.name], check=True)
