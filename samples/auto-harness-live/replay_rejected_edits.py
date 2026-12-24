"""Re-expand archived first edits with the local SDK. No model, retries or rescoring."""
import ast
import hashlib
import json
import subprocess
import tempfile
from pathlib import Path
from zipfile import ZipFile

from replay_complex_regressions import queries, bitmap, score

root = Path('artifacts/upstream').resolve()
cases = [
    ('study-18', 'issue-1', 'baseline'),
    ('study-18', 'issue-1', 'candidate'),
    ('study-18', 'issue-5', 'baseline'),
    ('complex-regression-x9', 'issue-1', 'candidate'),
    ('study-16', 'issue-3', 'candidate'),
    ('study-16', 'issue-8', 'candidate'),
    ('clone-regression-c17', 'issue-1', 'baseline'),
]


def tree_docs(source):
    tree = next(node for node in ast.parse(source).body
                if isinstance(node, ast.ClassDef) and node.name == 'MaxFenwickTree')
    return {node.name: ast.get_docstring(node, clean=False)
            for node in [tree, *tree.body] if isinstance(node, (ast.ClassDef, ast.FunctionDef))}


def replay(folder, study, issue, arm):
    archive = root / (study + '-evidence.zip')
    suite = 'upstream' if study.startswith('study-') else study.split('-')[0]
    pins = Path(f'docs/auto-harness-history/{suite}.sha256').read_text().splitlines()
    digest, = [line.split()[0] for line in pins if Path(line.split()[1]).resolve() == archive]
    if hashlib.sha256(archive.read_bytes()).hexdigest() != digest:
        raise ValueError(archive)
    with ZipFile(archive) as z, tempfile.TemporaryDirectory() as tmp:
        def entry(suffix):
            name, = [n for n in z.namelist() if n.endswith('/' + suffix)]
            return json.loads(z.read(name))

        g, = entry('reference.json')[issue]['groups']
        batch = entry('batch.json')
        problem = batch['Tasks'][int(issue.split('-')[1]) - 1]['Problem']
        prefix = f'{issue}/{arm}/'
        edit, = entry(prefix + 'request-1.json')['edits']
        sites = entry(prefix + 'sites.json')
        wd = Path(tmp).resolve()
        repo = g['repo']
        (wd / repo).mkdir()
        tree = {'ramda': 'source', 'more-itertools': 'more_itertools'}.get(repo, g['path'].split('/', 1)[1])
        data = subprocess.check_output(['git', '-C', root / repo, 'archive', g['base'], tree])
        subprocess.run(['tar', 'xf', '-', '-C', wd / repo], input=data, check=True)
        files = {s['path']: (wd / s['path']).read_text() for s in sites}
        (folder / 'in.json').write_text(json.dumps(dict(
            problem=problem, sites=sites, files=files, edit=edit,
            history=batch['Experience'] if arm == 'candidate' else [])))
        patch = folder / 'out.diff'
        subprocess.run(['dotnet', folder / 'bin/Release/net11.0/check.dll', folder / 'in.json', patch], check=True)
        subprocess.run(['git', 'apply', patch], cwd=wd, check=True)
        if study.startswith('complex-'):
            original = tree_docs(files[g['path']])
            updated = tree_docs((wd / g['path']).read_text())
            if any(name not in updated or updated[name] != doc for name, doc in original.items()):
                raise ValueError('Class or method documentation changed')
            print('Preserved docstrings', sum(doc is not None for doc in original.values()))
        bits = bitmap(score(wd, g), g['after'])
        print(study, issue, arm, sum(bits), len(bits))
        if study.startswith('complex-'):
            args, expected = queries()
            additional = bitmap(score(wd, dict(g, args=args)), expected)
            print('oracle', sum(additional), len(expected))
            bits = [*bits, *additional]
        if study == 'study-18' and issue == 'issue-1':
            # Both archived proposals used truthiness and lost leading empties.
            # Successful expansion does not imply a correct algorithm.
            return len(bits) == 4 and not bits[0] and all(bits[1:])
        return bool(bits) and all(bits)


if __name__ == '__main__':
    with tempfile.TemporaryDirectory(dir=root) as build:
        folder = Path(build)
        (folder / 'check.csproj').write_text("""
<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
<ItemGroup><ProjectReference Include="../../../src/Dougong.Evolution/Dougong.Evolution.csproj"/></ItemGroup>
</Project>
""")
        (folder / "Program.cs").write_text("""
using System.Text.Json;
using Dougong.Evolution;
using System.Reflection;
var data=JsonDocument.Parse(File.ReadAllText(args[0])).RootElement;
var edit=data.GetProperty("edit");
var sites=JsonSerializer.Deserialize<RepositoryUpstream.Site[]>(data.GetProperty("sites"),new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
var files=data.GetProperty("files").Deserialize<Dictionary<string,string>>()!;
var p=new RepositoryUpstream(sites,files,data.GetProperty("problem").GetString()!,[],true);
// Diagnose retrieval separately. Keep the archived edit independent of new hints.
var history=data.GetProperty("history").Deserialize<RepositoryLesson[]>()!;
if(history.Length>0){
    var current=new RepositoryUpstream(sites,files,data.GetProperty("problem").GetString()!,history,true);
    Console.WriteLine("Offline retrieval: "+JsonSerializer.Serialize(current.Evidence));
}
var ranges=p.Expand(edit);
var apply=typeof(RepositoryRepair).GetMethod("Apply",BindingFlags.Static|BindingFlags.NonPublic)!;
File.WriteAllText(args[1],(string)apply.Invoke(null,new object[]{new SdkPatchSource(new string('a',40),files),p.Shown,ranges,true})!);
""")
        subprocess.run(['dotnet', 'build', folder, '-c', 'Release', '-p:NuGetAudit=false', '-v:q'], check=True)
        results = [replay(folder, *case) for case in cases]
        raise SystemExit(0 if all(results) else 1)
