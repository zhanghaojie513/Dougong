using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dougong.Evolution;

internal static class IndependentAudit
{
    public static void Compare(string batch,string approvedPin)
    {
        var tasks = JsonSerializer.Deserialize<HarnessProject[]>(File.ReadAllBytes(Path.Combine(batch,"manifest.json")))!;
        var bytes = File.ReadAllBytes(Path.Combine(batch,"external.json"));
        _ = HarnessProjectCatalog.WithIndependentScoring(tasks,bytes,approvedPin);
        var cases = JsonSerializer.Deserialize<HarnessIndependentEvidence[]>(bytes)!.ToDictionary(x=>x.Id);
        var root = Path.Combine(batch,".dougong-desktop","auto-harness","service");
        foreach (var t in tasks)
        {
            var file = Directory.GetDirectories(root).Select(d=>Path.Combine(d,"verifiers",t.Id+".json"))
                .SingleOrDefault(File.Exists);
            if (file == null)
            {
                Console.WriteLine($"{t.Id}: missing verifier");
                continue;
            }
            var v = JsonSerializer.Deserialize<HarnessOpenVerifier>(File.ReadAllBytes(file))!;
            var external = cases[t.Id].Cases[2..];
            var result = HarnessProjectCatalog.AuditConsensus(t with { OpenVerifier=v },external);
            Console.WriteLine(JsonSerializer.Serialize(new {t.Id, total=external.Length, result}));
        }
    }

    public static byte[] Export(string batch,string pin)
    {
        var tasks=JsonSerializer.Deserialize<HarnessProject[]>(File.ReadAllBytes(Path.Combine(batch,"manifest.json")))!;
        var catalog=HarnessProjectCatalog.WithIndependentScoring(tasks,
            File.ReadAllBytes(Path.Combine(batch,"external.json")),pin,structuralReview:true);
        var service=Directory.GetDirectories(Path.Combine(batch,".dougong-desktop","auto-harness","service"))
            .Single(d=>File.Exists(Path.Combine(d,"contract.json")));
        static JsonElement Read(string path)=>JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(path));
        var journal=Directory.GetFiles(Path.Combine(service,"store","runs"),"journal.json",SearchOption.AllDirectories)
            .Select(Read).Single(j=>j.GetProperty("parentRun").ValueKind==JsonValueKind.Null);
        return catalog.ExportRepairExperience(journal,e=>Read(Path.Combine(service,"boundaries",e+".json")));
    }

    public static void Run(string batch, string approvedPin, int revision, string? experiencePin=null)
    {
        static string Key(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
        static JsonElement Read(string path) => JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(path));
        var tasks = JsonSerializer.Deserialize<HarnessProject[]>(File.ReadAllBytes(Path.Combine(batch,"manifest.json")))!;
        var evidence = File.ReadAllBytes(Path.Combine(batch,"external.json"));
        var freeze = Read(Path.Combine(batch,"freeze.json"));
        var structural = freeze.TryGetProperty("structuralReview",out var flag) && flag.GetBoolean();
        if (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(batch,"manifest.json")))) !=
            freeze.GetProperty("digest").GetString()) throw new InvalidDataException("Project snapshot changed.");
        var catalog = HarnessProjectCatalog.WithIndependentScoring(tasks,evidence,approvedPin,
            structuralReview:structural,structuralRevision:revision);
        if (freeze.TryGetProperty("experience",out var history))
        {
            if(experiencePin==null || history.GetString()!=experiencePin)
                throw new InvalidDataException("Supply the approved repair history pin.");
            var archive=File.ReadAllBytes(Path.Combine(batch,"experience.json"));
            catalog=tasks.All(p=>p.Files.Count==2) ? catalog.WithModuleRepairs(archive,experiencePin) :
                catalog.WithRepairExperience(archive,experiencePin);
        }
        else if(experiencePin!=null) throw new InvalidDataException("No repair history.");
        var counts = JsonSerializer.Deserialize<HarnessIndependentEvidence[]>(evidence)!
            .ToDictionary(t=>t.Id,t=>t.Cases.Length-8);
        var ids = tasks.ToDictionary(t=>Key(Key(t.Id)),t=>t.Id);
        var service = Directory.GetDirectories(Path.Combine(batch,".dougong-desktop","auto-harness","service"))
            .Single(d=>File.Exists(Path.Combine(d,"contract.json")));
        var seen = new HashSet<string>();
        void Verify(string taskKey, JsonElement score, string group)
        {
            var id = ids[taskKey];
            var eid = score.GetProperty("evidenceId").GetString()!;
            if (!Guid.TryParseExact(eid,"N",out _) || !seen.Add(eid))
                throw new InvalidDataException("Missing or duplicate execution.");
            var saved = Read(Path.Combine(service,"executions",eid+".json")).GetProperty("score");
            if (!JsonElement.DeepEquals(saved,score)) throw new InvalidDataException("Score drift.");
            var trace = score.GetProperty("executionEvidence");
            int passed = 0;
            bool submitted = trace.GetProperty("behaviorPassed").ValueKind == JsonValueKind.Number;
            if (trace.GetProperty("behaviorTotal").GetInt32()!=counts[id] ||
                trace.GetProperty("boundaryTotal").GetInt32()!=catalog.DerivedCount(id))
                throw new InvalidDataException("Test count drift.");
            if (submitted)
            {
                var files = JsonSerializer.Deserialize<Dictionary<string,string>>(
                    File.ReadAllBytes(Path.Combine(service,"projects",eid+".json")))!;
                var result = catalog.ReplayCases(id,files);
                var bits = string.Concat(result.Private.Concat(result.Derived).Select(x=>x?'1':'0'));
                passed = result.Private.Count(x=>x);
                if (!result.Examples.All(x=>x) || bits!=score.GetProperty("probePasses").GetString() ||
                    passed!=trace.GetProperty("behaviorPassed").GetInt32() ||
                    result.Derived.Count(x=>x)!=trace.GetProperty("boundaryPassed").GetInt32())
                    throw new InvalidDataException("Case replay mismatch.");
            }
            else if (score.GetProperty("passed").GetBoolean() || score.TryGetProperty("probePasses",out _))
                throw new InvalidDataException("Unsubmitted result credited.");
            var metrics = score.GetProperty("metrics");
            Console.WriteLine(JsonSerializer.Serialize(new {group,id,submitted,passed,total=counts[id],
                complete=score.GetProperty("passed").GetBoolean(),seconds=metrics.GetProperty("elapsedSeconds"),
                tokens=metrics.GetProperty("usage").GetProperty("tokens")}));
        }
        foreach (var file in Directory.GetFiles(Path.Combine(service,"feedback"),"*.json"))
        {
            var row = Read(file);
            Verify(row.GetProperty("id").GetString()!,row.GetProperty("score"),"foreground");
        }
        foreach (var dir in Directory.GetDirectories(Path.Combine(service,"store","runs")))
        {
            var j = Read(Path.Combine(dir,"journal.json"));
            if (j.GetProperty("stage").GetString()!="finished") throw new InvalidDataException("Unfinished run.");
            var original = j.GetProperty("result").GetProperty("original");
            var development = j.GetProperty("plan").GetProperty("developmentTasks").EnumerateArray()
                .Select(t=>t.GetProperty("id").GetString()).ToHashSet();
            foreach (var trial in j.GetProperty("trials").EnumerateArray())
            {
                string task = trial.GetProperty("taskId").GetString()!;
                string stage = j.GetProperty("parentRun").ValueKind==JsonValueKind.String ? "transfer" :
                    development.Contains(task) ? "development" : "validation";
                string side = JsonElement.DeepEquals(original,trial.GetProperty("version")) ? "baseline" : "candidate";
                Verify(task,trial.GetProperty("result"),stage+"-"+side);
            }
        }
    }
}
