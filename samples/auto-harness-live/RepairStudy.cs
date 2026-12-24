using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dougong.Evolution;

internal static class RepairStudy
{
    public static void Run(string batch,string evidencePin,string experiencePin,bool learn)
    {
        static string Hash(string s)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
        static JsonElement Read(string path)=>JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(path));
        var tasks=JsonSerializer.Deserialize<HarnessProject[]>(File.ReadAllBytes(Path.Combine(batch,"manifest.json")))!;
        var meta=Read(Path.Combine(batch,"freeze.json"));
        if(meta.GetProperty("split").EnumerateArray().Any(x=>x.GetString()!="development"))
            throw new InvalidDataException("Only dedicated development cohorts allowed.");
        var plain=HarnessProjectCatalog.WithIndependentScoring(tasks,File.ReadAllBytes(Path.Combine(batch,"external.json")),
            evidencePin,structuralReview:true);
        var bytes=File.ReadAllBytes(Path.Combine(batch,"experience.json"));
        var catalog=plain.WithRepairExperience(bytes,experiencePin);
        var service=Directory.GetDirectories(Path.Combine(batch,".dougong-desktop","auto-harness","service"))
            .Single(d=>File.Exists(Path.Combine(d,"contract.json")));
        var feedback=Directory.GetFiles(Path.Combine(service,"feedback"),"*.json").Select(Read)
            .ToDictionary(f=>f.GetProperty("id").GetString()!);
        var observations=new List<HarnessRepairObservation>();
        foreach(var p in tasks)
        {
            var score=feedback[Hash(Hash(p.Id))].GetProperty("score");
            var eid=score.GetProperty("evidenceId").GetString()!;
            if(!Guid.TryParseExact(eid,"N",out _) || !score.GetProperty("completed").GetBoolean() ||
                !JsonElement.DeepEquals(score,Read(Path.Combine(service,"executions",eid+".json")).GetProperty("score")))
                throw new InvalidDataException("Unmeasured or mismatched submission.");
            var log=Read(Path.Combine(service,"boundaries",eid+".json"));
            if(log.GetProperty("reviewBeforeSubmit").GetBoolean()) throw new InvalidDataException("Expected an unassisted source.");
            var first=log.GetProperty("submissions")[0];
            string source=first.GetProperty("source").GetString()!;
            if(source!=first.GetProperty("arguments").GetProperty(p.Files.Keys.Single()[..^3]).GetString())
                throw new InvalidDataException("Source drift.");
            if(learn)
            {
                observations.Add(plain.LearnRepair(p.Id,eid,source,score.GetProperty("metrics").GetProperty("usage").GetProperty("tokens").GetInt64(),
                    score.GetProperty("executionEvidence").GetProperty("rejectedEdits").GetInt32()));
                continue;
            }
            var off=catalog.PreviewRepair(p.Id,false);
            var on=catalog.PreviewRepair(p.Id,true);
            object Check(HarnessRepairPreview preview)
            {
                string js=preview.Source??source;
                var r=plain.ReplayCases(p.Id,new Dictionary<string,string>{{p.Files.Keys.Single(),js}});
                return new{sha=Hash(js),preview.Strategy,preview.EvidenceIds,examples=r.Examples.Count(b=>b),
                    shared=r.Derived.Count(b=>b),passed=r.Private.Count(b=>b),total=r.Private.Length};
            }
            Console.WriteLine(JsonSerializer.Serialize(new{p.Id,eid,source=Hash(source),off=Check(off),on=Check(on)}));
        }
        if(learn) Console.WriteLine(JsonSerializer.Serialize(observations));
    }
}
