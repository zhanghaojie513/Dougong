using System.Diagnostics;
using System.Text.Json;
using Dougong.Evolution;
internal static class RepositoryReplay
{
    internal static async Task Run(string frozen,string pin,string records,string output,bool paired)
    {
        var bytes=File.ReadAllBytes(frozen);
        var repair=new RepositoryRepair(bytes,pin);
        var json=new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var batch=JsonSerializer.Deserialize<RepositoryRepairBatch>(bytes)!;
        foreach(var task in batch.Tasks)
        foreach(var side in new[]{"baseline","candidate"})
        {

            var row=Path.Combine(records,task.Id,paired?"baseline":side);
            if(!File.Exists(Path.Combine(row,"run.json")))continue;
            var prior=JsonSerializer.Deserialize<RepositoryRepairRun>(File.ReadAllBytes(Path.Combine(row,"run.json")),json)!;
            var dir=Path.Combine(output,task.Id,side);
            if(Directory.Exists(dir))throw new InvalidDataException("Duplicate replay.");
            if(prior.Id!=task.Id||prior.Reuse!=(!paired && side=="candidate"))
                throw new InvalidDataException("Record mismatch.");
            var projected=Path.Combine(row,"projection.json");
            var projection=File.Exists(projected)
                ? JsonSerializer.Deserialize<RepositoryProjection>(File.ReadAllBytes(projected),json)!
                : new RepositoryProjection([],[]);
            RepositoryRange[] ranges=projection.Edits;
            if(prior.Bills.Length>0)
            {
                var evidence=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(row,$"request-{prior.Bills.Length}.json")));
                if(evidence.GetProperty("id").GetString()!=task.Id || evidence.GetProperty("reuse").GetBoolean()!=prior.Reuse)
                    throw new InvalidDataException("Request mismatch.");
                ranges=[..ranges,..evidence.GetProperty("edits")[0].GetProperty("edits").Deserialize<RepositoryRange[]>(json)!];
            }
            var clock=Stopwatch.StartNew();
            var result=await repair.ReplayAsync(task.Id,ranges,dir,paired || prior.Reuse,side=="candidate");
            if(!paired && File.Exists(projected) && result.PatchHash!=prior.Validation.PatchHash)
                throw new InvalidDataException("Reconstructed patch drift.");
            var updated=prior with {Lessons=paired && side=="candidate"?batch.Experience.Select(x=>x.Commit).ToArray():prior.Lessons,Reuse=side=="candidate",Seconds=prior.Seconds+(decimal)clock.Elapsed.TotalSeconds,Validation=result};
            File.WriteAllBytes(Path.Combine(dir,"run.json"),JsonSerializer.SerializeToUtf8Bytes(updated,json));
            Console.WriteLine($"{task.Id} {side} {result.Outcome} {result.Checks.Count}");
        }
    }

    // Both arms use the historical policy. The only treatment is submission normalization.
    internal static async Task Preflight(string root,string pin,int end,bool binding=false)
    {
        var json=new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var blob=File.ReadAllBytes(Path.Combine(root,"batch.json"));
        var sdk=new RepositoryRepair(blob,pin);
        var batch=JsonSerializer.Deserialize<RepositoryRepairBatch>(blob)!;
        var final=binding && pin=="32114221ED0C7C1F1535E6FDC9EF4FD572D920CF2F87B2B08401F79E10999A42";
        var service=Directory.GetDirectories(Path.Combine(final && end==10?Path.GetFullPath(Path.Combine(root,"..","thrift-01")):root,".dougong-desktop","auto-harness","service"))
            .Single(d=>Directory.Exists(Path.Combine(d,"repository",final && end==10?"12BD4DB7688BA69DF76B52BF4D2CDA8E3A3B548C49E88F547BA3BDA51E26C4EA":pin)));
        if(end is not (10 or 12 or 14))throw new ArgumentOutOfRangeException(nameof(end));
        foreach(var task in batch.Tasks.Take(end))
        foreach(bool treatment in new[]{false,true})
        {
            var arm=treatment?"preflight":"control";
            var path=Path.Combine(service,treatment && !binding?"repository-preflight":"repository",final && end==10?"12BD4DB7688BA69DF76B52BF4D2CDA8E3A3B548C49E88F547BA3BDA51E26C4EA":pin,task.Id,"candidate");
            var output=Path.Combine(root,binding?"paired":"verified",task.Id,arm);
            if(File.Exists(Path.Combine(output,"run.json")) || !File.Exists(Path.Combine(path,"run.json")))continue;
            var prior=JsonSerializer.Deserialize<RepositoryRepairRun>(File.ReadAllBytes(Path.Combine(path,"run.json")),json)!;
            if(prior.Id!=task.Id || !prior.Reuse || prior.Lessons.Length!=0 || prior.Bills.Length==0)throw new InvalidDataException("Unexpected projection or identity.");
            JsonElement Args(int index)
            {
                var req=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(path,$"request-{index}.json")));
                if(req.GetProperty("id").GetString()!=task.Id || !req.GetProperty("reuse").GetBoolean() ||
                   req.GetProperty("usage").GetProperty("tokens").GetInt64()!=prior.Bills[index-1])throw new InvalidDataException("Request drift.");
                return req.GetProperty("edits")[0];
            }
            var clock=Stopwatch.StartNew();
            var result=await sdk.ReviewFirstAsync(task.Id,Args(prior.Bills.Length),output,normalize:treatment,binding:binding && treatment);
            var elapsed=(decimal)clock.Elapsed.TotalSeconds;
            if(!(binding && treatment) && result.PatchHash!=prior.Validation.PatchHash)throw new InvalidDataException("Replay differs from original patch.");
            var updated=prior with {Seconds=prior.Seconds+elapsed,Validation=result};
            Console.WriteLine($"{task.Id} {arm} {result.Outcome} {result.Checks.Count}");
            if(result.Checks.Count!=2)throw new InvalidDataException(result.Reason);
            if(binding)
            {
                File.WriteAllBytes(Path.Combine(output,"run.json"),JsonSerializer.SerializeToUtf8Bytes(updated,json));
                continue;
            }
            // Freeze the first response and change only the switch. Never replace observed usage/scores.
            foreach(var enabled in new[]{false,true})
            {
                var label=enabled?"on":"off";
                var counter=Path.Combine(output,"first-"+label);
                Directory.CreateDirectory(counter);
                try
                {
                    var probe=enabled==treatment && prior.Bills.Length==1 ? result :
                        await sdk.ReviewFirstAsync(task.Id,Args(1),counter,normalize:enabled);
                    File.WriteAllBytes(Path.Combine(counter,"audit.json"),JsonSerializer.SerializeToUtf8Bytes(probe,json));
                }
                catch(InvalidDataException e) { File.WriteAllText(Path.Combine(counter,"invalid.txt"),e.Message); }
            }
            File.WriteAllBytes(Path.Combine(output,"run.json"),JsonSerializer.SerializeToUtf8Bytes(updated,json));
        }
    }
}
