using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Dougong.Evolution;

/// <summary>Revalidate a post-generation SDK change on every original independent development request.</summary>
internal static class ScopeRevision
{
    internal const string Batch="413ADE1A72C741ED7BD88EFF00CC8BF9DABD74E8E74FE62B545C16D08768A322";
    internal static string Original(string root)=>Path.GetFullPath(Path.Combine(root,"..","adapters-01"));

    internal static async Task Run(string root,string expected)
    {
        var seal=File.ReadAllBytes(Path.Combine(root,"seal.json"));
        if(Convert.ToHexString(SHA256.HashData(seal))!=expected)throw new InvalidDataException("Revision drift.");
        foreach(var pair in JsonSerializer.Deserialize<Dictionary<string,string>>(seal)!)
            if(!StringComparer.OrdinalIgnoreCase.Equals(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(pair.Key))),pair.Value))
                throw new InvalidDataException("Input drift.");
        var blob=File.ReadAllBytes(Path.Combine(root,"batch.json"));
        var original=File.ReadAllBytes(Path.Combine(Original(root),"batch.json"));
        if(Convert.ToHexString(SHA256.HashData(original))!=Batch)throw new InvalidDataException("Original drift.");
        var prior=JsonSerializer.Deserialize<JsonElement>(original);
        var current=JsonSerializer.Deserialize<JsonElement>(blob);
        if(!JsonElement.DeepEquals(prior.GetProperty("Experience"),current.GetProperty("Experience")) ||
           Enumerable.Range(0,14).Except([10,11]).Any(i=>!JsonElement.DeepEquals(prior.GetProperty("Tasks")[i],current.GetProperty("Tasks")[i])))
            throw new InvalidDataException("Unchanged cohort drift.");
        var repair=new RepositoryRepair(blob,Convert.ToHexString(SHA256.HashData(blob)));
        var rows=JsonSerializer.Deserialize<RepositoryRepairBatch>(blob)!.Tasks;
        var json=new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var service=Directory.GetDirectories(Path.Combine(Original(root),".dougong-desktop","auto-harness","service")).Single();
        for(int i=0;i<10;i++)
        foreach(var arm in (i%2==0?new[]{"binding","scope"}:new[]{"scope","binding"}))
        {
            var id=rows[i].Id;
            var input=Path.Combine(service,"repository-"+arm,Batch,id,"candidate");
            var output=Path.Combine(root,"development",id,arm);
            if(Directory.Exists(output))throw new InvalidDataException("Duplicate replay.");
            var run=JsonSerializer.Deserialize<RepositoryRepairRun>(File.ReadAllBytes(Path.Combine(input,"run.json")),json)!;
            var request=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(input,"request-1.json")));
            if(run.Bills.Length!=1 || run.Lessons.Length!=0 || run.Bills[0]!=request.GetProperty("usage").GetProperty("tokens").GetInt64() ||
               request.GetProperty("id").GetString()!=id || request.GetProperty("edits").GetArrayLength()!=1 || !run.Reuse)
                throw new InvalidDataException("Unexpected development input.");
            var timer=Stopwatch.StartNew();
            var validation=await repair.ReviewFirstAsync(id,request.GetProperty("edits")[0],output,binding:true,scoped:arm=="scope");
            if(arm=="binding" && validation.PatchHash!=run.Validation.PatchHash)
                throw new InvalidDataException("Control patch drift.");
            var updated=run with {Seconds=run.Seconds+(decimal)timer.Elapsed.TotalSeconds,Validation=validation};
            File.WriteAllBytes(Path.Combine(output,"run.json"),JsonSerializer.SerializeToUtf8Bytes(updated,json));
            Console.WriteLine($"{id} {arm} {validation.Outcome} {updated.Seconds}");
        }
    }
}
