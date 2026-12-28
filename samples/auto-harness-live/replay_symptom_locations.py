"""Compare recorded development sites to current SDK locations without model requests."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile

study = Path(sys.argv[1]).resolve()
seal = json.loads((study / 'seal.json').read_bytes())
for name in ('batch.json', 'reference.json'):
    digest, = [v for k, v in seal.items() if Path(k).resolve() == study / name]
    if hashlib.sha256((study / name).read_bytes()).hexdigest() != digest:
        raise ValueError(name)

# Feed only the original problem and source index to Locate. Consult the
# private declaration and changed lines strictly after generating the prompt.
with tempfile.TemporaryDirectory(dir=study.parent) as tmp:
    folder = Path(tmp)
    (folder / 'probe.csproj').write_text('''
<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><OutputType>Exe</OutputType></PropertyGroup>
<ItemGroup><ProjectReference Include="../../../src/Dougong.Evolution/Dougong.Evolution.csproj"/></ItemGroup>
</Project>
''')
    (folder / 'Program.cs').write_text('''
using System.Reflection;
using System.Text.Json;
using System.Diagnostics;
using Dougong.Evolution;
var d=args[0];
var batch=JsonSerializer.Deserialize<RepositoryRepairBatch>(File.ReadAllBytes(Path.Combine(d,"batch.json")))!;
var refs=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(d,"reference.json"))).RootElement;
var index=typeof(SdkPatchValidator).GetMethod("SymptomIndex",BindingFlags.NonPublic|BindingFlags.Static)!;
foreach(var t in batch.Tasks.Take(10)){
    if(!Directory.EnumerateFiles(Path.Combine(d,"wall"),t.Id+"-*.start").Any())continue;
    var idx=await (Task<string>)index.Invoke(null,[t.Plan.Repository,t.Plan.BaseCommit,CancellationToken.None])!;
    var sites=RepositorySymptoms.Locate(idx,t.Problem);
    var files=new Dictionary<string,string>();
    foreach(var path in sites.Select(s=>s.Path).Distinct()){
        var cmd=new ProcessStartInfo("git"){RedirectStandardOutput=true};
        foreach(var arg in new[]{"-C",t.Plan.Repository,"show",t.Plan.BaseCommit+":"+path})cmd.ArgumentList.Add(arg);
        using var proc=Process.Start(cmd)!;
        files[path]=proc.StandardOutput.ReadToEnd();
        proc.WaitForExit();
        if(proc.ExitCode!=0)throw new InvalidDataException(path);
    }
    var plan=new RepositoryUpstream(sites,files,t.Problem,batch.Experience.ToArray(),true);
    const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
    var prompt=(string)typeof(RepositoryUpstream).GetProperty("LinePrompt",flags)!.GetValue(plan)!;
    var schema=(JsonElement)typeof(RepositoryUpstream).GetProperty("LineSchema",flags)!.GetValue(plan)!;
    var ids=schema.GetProperty("properties").GetProperty("edits").GetProperty("items")
        .GetProperty("properties").GetProperty("target").GetProperty("enum").Deserialize<string[]>()!;
    var shown=System.Text.RegularExpressions.Regex.Matches(prompt,@"(?m)^([A-F0-9]{8})[|]")
        .Select(m=>m.Groups[1].Value).ToArray();
    if(ids.Length==0 || !ids.SequenceEqual(shown) || ids.Distinct().Count()!=ids.Length)
        throw new InvalidDataException("Visible target mismatch: "+t.Id);
    // Optional protocol fixtures are used only after localization. Never
    // provide a reference answer or upstream path to the retrieval pass.
    if(args.Length>1 && args[1]=="--check-edits" && Path.GetFileName(d)=="study-23")
    {
        var edits=new List<object>();
        void Replace(string original,string replacement)
        {
            var line=prompt.Split((char)10).Single(l=>l.Length>9 && l[8]=='|' && l[9..]==original);
            edits.Add(new {target=line[..8],text=replacement});
        }
        switch(t.Id){
            case "issue-1":
                Replace("    next(inposed)","    next(inposed, None)");
                break;
            case "issue-3":
                Replace("    result = next(seq) if initial == no_default else initial",
                    "    if initial == no_default:\\n        try:\\n            result = next(seq)\\n        except StopIteration:\\n            return\\n    else:\\n        result = initial");
                break;
            case "issue-5":
                Replace("        while True:","        while line_no < len(tb_lines):");
                Replace("                if _underline_re.match(tb_lines[line_no + 1]):",
                    "                if line_no + 1 < len(tb_lines) and _underline_re.match(tb_lines[line_no + 1]):");
                break;
        }
        if(edits.Count>0){
            var ranges=typeof(RepositoryUpstream).GetMethod("ExpandLines",flags)!.Invoke(plan,[JsonSerializer.SerializeToElement(new {edits})]);
            File.WriteAllText(t.Id+".ranges",JsonSerializer.Serialize(ranges));
        }
    }
    if(args.Length>1 && args[1]=="--check-edits" && Path.GetFileName(d)=="study-24" && t.Id=="issue-1")
    {
        var request=Directory.EnumerateFiles(Path.Combine(d,".dougong-desktop","auto-harness"),"request-1.json",SearchOption.AllDirectories)
            .Single(f=>f.Replace(Path.DirectorySeparatorChar,'/').EndsWith("/issue-1/candidate/request-1.json",StringComparison.Ordinal));
        using var receipt=JsonDocument.Parse(File.ReadAllBytes(request));
        var submission=receipt.RootElement.GetProperty("edits")[0];
        var ranges=typeof(RepositoryUpstream).GetMethod("ExpandLines",flags)!.Invoke(plan,[submission]);
        File.WriteAllText(t.Id+".ranges",JsonSerializer.Serialize(ranges));
    }
    File.WriteAllText(t.Id+".json",JsonSerializer.Serialize(new {sites,plan.Prompt,plan.Evidence}));
}
'''.replace('var refs=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(d,"reference.json"))).RootElement;', ''))
    subprocess.run(['dotnet', 'build', folder, '-c', 'Release', '-p:NuGetAudit=false', '-v:q'], check=True)
    subprocess.run(['dotnet', folder / 'bin/Release/net11.0/probe.dll', study, *sys.argv[2:]], cwd=folder, check=True)
    refs = json.loads((study / 'reference.json').read_bytes())
    for result in sorted(folder.glob('issue-*.json')):
        key = result.stem
        current = json.loads(result.read_bytes())
        recorded = [json.loads(f.read_bytes()) for f in study.glob(
            f'.dougong-desktop/auto-harness/service/*/repository-*/*/{key}/*/sites.json')]
        if not recorded or any(row != recorded[0] for row in recorded):
            raise ValueError(key)
        for g in refs[key]['groups']:
            def hit(rows):
                return any(s['path'] == g['path'] and s['name'] == g['api'] for s in rows)
            sites = [{k.lower(): v for k, v in s.items()} for s in current['sites']]
            print(key, g['api'], hit(recorded[0]), '->', hit(sites), [s['name'] for s in sites], 'offline evidence', current['Evidence'])

    if '--check-edits' in sys.argv:
        if study.name not in ('study-23','study-24'):
            raise ValueError('Edit fixtures require study-23 or study-24')
        sys.path.insert(0,str(Path(__file__).resolve().parent/'upstream'))
        from verify import score, bitmap
        commits={t["Id"]:t["Plan"]["BaseCommit"] for t in json.loads((study/"batch.json").read_bytes())["Tasks"]}
        keys=('issue-1','issue-3','issue-5') if study.name=='study-23' else ('issue-1',)
        for key in keys:
            group,=refs[key]['groups']
            edits=json.loads((folder/(key+'.ranges')).read_bytes())
            repo=study/key
            file=group['path']
            original=subprocess.check_output(['git','-C',repo,'show',commits[key]+':'+file]).decode().splitlines(keepends=True)
            for edit in sorted(edits,key=lambda e:-e['Start']):
                if edit['Path']!=file or edit['Start']!=edit['End']:
                    raise ValueError(edit)
                original[edit['Start']-1]=edit['Text']+chr(10)
            with tempfile.TemporaryDirectory() as tmp:
                tree=Path(tmp).resolve()
                subprocess.run(['git','-C',repo,'--work-tree='+str(tree),'restore','--source='+commits[key],'--worktree','--','.'],check=True)
                (tree/file).write_text(''.join(original))
                if not all(bitmap(score(tree,group),group['after'])):
                    raise ValueError(key)
            print(key,'offline fixture passed',len(group['after']))
