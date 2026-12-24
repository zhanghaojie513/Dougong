using Dougong.Evolution;
using System.Security.Cryptography;
using System.Text.Json;

internal static class ModuleStudy
{
    private sealed record Record(HarnessProject Project, Dictionary<string,string> Files,string Id,int Passed);

    internal static void Run(string folder,string pin,string recordsPin)
    {
        var history=File.ReadAllBytes(Path.Combine(folder,"experience.json"));
        var bytes=File.ReadAllBytes(Path.Combine(folder,"records.json"));
        if(Convert.ToHexString(SHA256.HashData(bytes))!=recordsPin) throw new InvalidDataException("Record drift.");
        var rows=JsonSerializer.Deserialize<Record[]>(bytes)!;
        var seen=new HashSet<string>();
        foreach(var r in rows)
        {
            var p=r.Project with { Examples=r.Project.Examples.Take(16).ToArray() };
            if(!seen.Add(p.Id) || !Guid.TryParseExact(r.Id,"N",out _)) throw new InvalidDataException();
            var baseline=new HarnessProjectCatalog([p]);
            var catalog=baseline.WithModuleRepairs(history,pin);
            var before=baseline.ReplayCases(p.Id,r.Files).Private;
            if(before.Count(x=>x)!=r.Passed || baseline.PreviewSubmissionRepair(p.Id,r.Files)!=null)
                throw new InvalidDataException("Original replay mismatch.");
            var proposal=catalog.PreviewSubmissionRepair(p.Id,r.Files);
            var after=catalog.ReplayCases(p.Id,proposal??r.Files).Private;
            Console.WriteLine(JsonSerializer.Serialize(new {p.Id,evidence=r.Id, old=r.Passed, current=after.Count(x=>x),
                total=after.Length, lost=before.Zip(after).Count(pair=>pair.First&&!pair.Second),
                changed=proposal?.Keys.Where(k=>proposal[k]!=r.Files[k]).ToArray()}));
        }
    }

    internal static void Compare(string folder,string freezeHash,bool submissions)
    {
        byte[] Bytes(string n)=>File.ReadAllBytes(Path.Combine(folder,n+".json"));
        string Pin(string n)=>Convert.ToHexString(SHA256.HashData(Bytes(n)));
        if(Pin("freeze")!=freezeHash) throw new InvalidDataException();
        var meta=JsonSerializer.Deserialize<JsonElement>(Bytes("freeze"));
        if(Pin("manifest")!=meta.GetProperty("digest").GetString()) throw new InvalidDataException();
        var tasks=JsonSerializer.Deserialize<HarnessProject[]>(Bytes("manifest"))!;
        var plain=HarnessProjectCatalog.WithIndependentScoring(tasks,Bytes("external"),meta.GetProperty("external").GetString()!,structuralReview:true);
        var approved=meta.GetProperty("experience").GetString()!;
        var catalog=plain.WithModuleRepairs(Bytes("experience"),approved);
        var source=new Dictionary<string,Dictionary<string,string>>();
        if(submissions)
        {
            var service=Directory.GetDirectories(Path.Combine(folder,".dougong-desktop","auto-harness","service"))
                .Single(d=>File.Exists(Path.Combine(d,"contract.json")));
            var main=Directory.GetFiles(Path.Combine(service,"store","runs"),"journal.json",SearchOption.AllDirectories)
                .Select(f=>JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(f)))
                .Single(j=>j.GetProperty("parentRun").ValueKind==JsonValueKind.Null);
            if(main.GetProperty("stage").GetString()!="finished") throw new InvalidDataException("Incomplete campaign.");
            var index=tasks.ToDictionary(p=>Convert.ToHexString(SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(plain.Example(p.Id).Key))));
            var allowed=main.GetProperty("plan").GetProperty("developmentTasks").EnumerateArray()
                .Select(t=>t.GetProperty("id").GetString()).ToHashSet();
            foreach(var t in main.GetProperty("trials").EnumerateArray())
            {
                var key=t.GetProperty("taskId").GetString()!;
                if(!allowed.Contains(key) || !JsonElement.DeepEquals(t.GetProperty("version"),
                    main.GetProperty("result").GetProperty("original"))) continue;
                var p=index[key];
                var result=t.GetProperty("result");
                var eid=result.GetProperty("evidenceId").GetString()!;
                if(!Guid.TryParseExact(eid,"N",out _)) throw new InvalidDataException();
                if(result.GetProperty("executionEvidence").GetProperty("behaviorPassed").ValueKind!=JsonValueKind.Number)
                    continue;
                var files=JsonSerializer.Deserialize<Dictionary<string,string>>(
                    File.ReadAllBytes(Path.Combine(service,"projects",eid+".json")))!;
                var scores=plain.ReplayCases(p.Id,files);
                if(string.Concat(scores.Private.Concat(scores.Derived).Select(x=>x?'1':'0'))!=
                    result.GetProperty("probePasses").GetString()) throw new InvalidDataException("Submission drift.");
                source.Add(p.Id,files);
            }
        }
        foreach(var (p,role) in tasks.Zip(meta.GetProperty("split").EnumerateArray()))
        {
            if(role.GetString()!="development") continue;
            if(submissions && !source.ContainsKey(p.Id))
            {
                Console.WriteLine(JsonSerializer.Serialize(new {p.Id,unsubmitted=true}));
                continue;
            }
            var draft=submissions ? catalog.PreviewSubmissionRepair(p.Id,source[p.Id]) : catalog.PreviewModules(p.Id);
            var original=submissions ? plain.ReplayCases(p.Id,source[p.Id]).Private : plain.AuditOriginalModules(p.Id);
            var next=draft==null?original:catalog.ReplayCases(p.Id,draft).Private;
            Console.WriteLine(JsonSerializer.Serialize(new { p.Id, proposed=draft!=null, old=original.Count(x=>x),
                current=next.Count(x=>x), total=original.Length, lost=original.Zip(next).Count(pair=>pair.First&&!pair.Second) }));
        }
    }
}
