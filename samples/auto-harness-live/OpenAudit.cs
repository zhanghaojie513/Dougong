using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dougong.Evolution;

internal static class OpenAudit
{
    internal static void Run(string batch,string repairs)
    {
        static string Sha(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
        static T LoadFile<T>(string dir, string name) =>
            JsonSerializer.Deserialize<T>(File.ReadAllBytes(Path.Combine(dir, name+".json")))!;
        static string Service(string dir) => Directory.GetDirectories(Path.Combine(dir,".dougong-desktop","auto-harness","service"))
            .Single(d => Path.GetFileName(d).Length == 64);
        var root = Service(batch);
        var run = Directory.GetDirectories(Path.Combine(root,"store","runs")).Single();
        var log = LoadFile<JsonElement>(run,"journal");
        if (log.GetProperty("stage").GetString()!="finished") throw new InvalidDataException();
        var projects = LoadFile<HarnessProject[]>(batch,"manifest");
        var original = log.GetProperty("result").GetProperty("original");
        var inputs = LoadFile<HarnessProject[]>(repairs,"manifest").ToDictionary(p=>p.Id);
        var catalog = new HarnessProjectCatalog(projects);
        var summary = new List<object>();
        foreach(var t in log.GetProperty("trials").EnumerateArray())
        {
            var p=projects.Single(x=>Sha(Sha(x.Id))==t.GetProperty("taskId").GetString());
            var baseline=JsonElement.DeepEquals(t.GetProperty("version"),original);
            var result=t.GetProperty("result");
            var e=result.GetProperty("executionEvidence");
            var eid=result.GetProperty("evidenceId").GetString()!;
            if (!Guid.TryParseExact(eid,"N",out _)) throw new InvalidDataException();
            var checks=p.OpenVerifier!.Compile(p);
            var saved=LoadFile<JsonElement>(Path.Combine(root,"boundaries"),eid).GetProperty("generated");
            if(!JsonElement.DeepEquals(saved,JsonSerializer.SerializeToElement(checks,new JsonSerializerOptions(JsonSerializerDefaults.Web))))
                throw new InvalidDataException("Probe drift.");
            bool submitted=e.GetProperty("behaviorPassed").ValueKind==JsonValueKind.Number;
            var count=submitted ? e.GetProperty("behaviorPassed").GetInt32() : 0;
            var after=count;
            if(submitted)
            {
                var files=LoadFile<Dictionary<string,string>>(Path.Combine(root,"projects"),eid);
                var derived=e.GetProperty("boundaryPassed").GetInt32();
                if(catalog.Review(p.Id,files)!=(p.Examples.Length,count,derived))
                    throw new InvalidDataException("Replay drift.");
                if(baseline && inputs.Remove(p.Id,out var snapshot))
                {
                    var fix=LoadFile<HarnessRepairResult>(Path.Combine(Service(repairs),"repairs"),p.Id);
                    if (!files.SequenceEqual(snapshot.Files) || Sha(files.Single().Value)!=fix.OriginalHash ||
                        fix.FailedBefore!=checks.Length-derived ||
                        !JsonElement.DeepEquals(JsonSerializer.SerializeToElement(p with { Files=files }),JsonSerializer.SerializeToElement(snapshot)))
                        throw new InvalidDataException("Snapshot drift.");
                    if(fix.Replacement!=null)
                    {
                        files[files.Keys.Single()]=fix.Replacement;
                        if(fix.FailedAfter!=0 || fix.FailedBefore<=0) throw new InvalidDataException();
                        var review=catalog.Review(p.Id,files);
                        after=review.Private;
                        if(review.Examples!=p.Examples.Length || review.Derived!=checks.Length)
                            throw new InvalidDataException("Repair drift.");
                    }
                }
            }
            summary.Add(new {p.Id,baseline,submitted,count,total=p.Tests.Length,after});
        }
        if(inputs.Count!=0)throw new InvalidDataException();
        Console.WriteLine(JsonSerializer.Serialize(summary));
    }
}
