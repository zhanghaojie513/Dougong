using System.Security.Cryptography;
using System.Text.Json;
using Dougong.Evolution;

internal static class RepositoryGate
{
    internal static async Task Run(string root,string pin,string parent,bool preflight=false,bool binding=false,bool scoped=false,string? pairSeal=null,bool flow=false,bool memory=false,bool extension=false)
    {
        var json=new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var frozen=File.ReadAllBytes(Path.Combine(root,"batch.json"));
        _=new RepositoryRepair(frozen,pin);
        var rows=JsonSerializer.Deserialize<RepositoryRepairBatch>(frozen)!.Tasks;
        var upstream=rows.Any(t=>t.Upstream);
        var discovery=upstream || rows.Any(t=>t.Discover);
        if(discovery && (!memory || pairSeal==null || rows.Any(t=>upstream?!t.Upstream:!t.Discover)))throw new InvalidDataException("Discovery requires a sealed independent campaign.");
        var revised=false;
        var paired=pairSeal!=null;
        if(paired)
        {
            var audit=new System.Diagnostics.ProcessStartInfo("/usr/bin/python3"){UseShellExecute=false};
            foreach(var arg in new[]{"-B",upstream?"samples/auto-harness-live/upstream/audit.py":discovery?"samples/auto-harness-live/discovery/audit.py":memory?"samples/auto-harness-live/coordination/audit.py":flow?"samples/auto-harness-live/stream/audit.py":"samples/auto-harness-live/paired/audit.py",root,parent=="main"?"12":"14",pairSeal!})audit.ArgumentList.Add(arg);
            using var process=System.Diagnostics.Process.Start(audit)!;
            await process.WaitForExitAsync();
            if(process.ExitCode!=0)throw new InvalidDataException("Paired audit failed.");
        }
        else if(scoped)
        {
            string Sha(string f)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)));
            var seal=Path.Combine(root,"seal.json");
            if(Sha(seal)!="F60D106C4960B284F86BA332ABA0FC9061FFA9A4DD948D48C805051018935856" ||
               pin!="F28C2851CA39AAA1180B2D199B9B567678B9F2D07EC08715328D73E1AAE32848")
                throw new InvalidDataException("Unknown scope campaign.");
            foreach(var pair in JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllBytes(seal))!)
                if(!StringComparer.OrdinalIgnoreCase.Equals(Sha(pair.Key),pair.Value))
                    throw new InvalidDataException("Scope study drift.");
            if(Sha(Path.Combine(root,"reference.json"))!="D6C0FC3878165457858F11A3229C02819ABDCC1A062F3F07ADAB226B18C35359")
                throw new InvalidDataException("Reference drift.");
        }
        else if(preflight)
        {
            static string Digest(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
            if(pin!="12BD4DB7688BA69DF76B52BF4D2CDA8E3A3B548C49E88F547BA3BDA51E26C4EA" ||
                Digest(Path.Combine(root,"reference.json"))!="958E66F72265999A2B2A0101253AE7ED1072173961E639D08CA98D73366DCBEB" ||
                Digest(Path.Combine(root,"design.json"))!="380BDFE51FD11B8174F498BDA9925EC94CCE039A05DC3EAFB5CF934C43D877B2")
                throw new InvalidDataException("Unrecognized frozen preflight study.");
        }
        var reference=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(root,"reference.json")));
        var service=Path.Combine(root,".dougong-desktop","auto-harness","service");
        var live=Directory.GetDirectories(service).Select(p=>Path.Combine(p,memory?"repository-cold":paired?"repository-first":scoped?"repository-binding":"repository",pin)).Single(Directory.Exists);
        T Read<T>(string file)=>JsonSerializer.Deserialize<T>(File.ReadAllBytes(file),json)!;
        RepositoryRepairRun Load(string id,bool reuse)
        {
            var blind=binding && rows.Skip(10).Any(t=>t.Id==id);
            var suffix=Path.Combine(id,preflight ? (reuse?"preflight":"control") : (reuse?"candidate":"baseline"));
            var folder=memory?Path.Combine(Directory.GetParent(live)!.Parent!.FullName,reuse?"repository-memory":"repository-cold",pin,id,reuse?"candidate":"baseline"):scoped ? Path.Combine(Directory.GetParent(live)!.Parent!.FullName,paired?(reuse?(flow?"repository-flow":"repository-boundary"):"repository-first"):reuse?"repository-scope":"repository-binding",pin,id,"candidate") : preflight
                ? Path.Combine(Directory.GetParent(live)!.Parent!.FullName,reuse && blind?"repository-binding":reuse && !binding?"repository-preflight":"repository",pin,id,"candidate")
                : Path.Combine(live,suffix);
            var recorded=revised && !blind;
            if(recorded)
            {
                var original=Path.Combine(ScopeRevision.Original(root),".dougong-desktop","auto-harness","service");
                folder=Path.Combine(Directory.GetDirectories(original).Single(),reuse?"repository-scope":"repository-binding",ScopeRevision.Batch,id,"candidate");
            }
            var raw=Read<RepositoryRepairRun>(Path.Combine(folder,"run.json"));
            if(discovery)
            {
                var receipt=Read<JsonElement>(Path.Combine(root,"wall",id+(reuse?"-memory":"-cold")+".json"));
                var seconds=receipt.GetProperty("seconds").GetDecimal();
                if(seconds<raw.Seconds || seconds>420 || receipt.GetProperty("status").GetInt32()!=0 ||
                    receipt.GetProperty("digest").GetString()!=pin || receipt.GetProperty("id").GetString()!=id ||
                    receipt.GetProperty("reuse").GetBoolean()!=reuse)throw new InvalidDataException("Invalid full host timing.");
                raw=raw with {Seconds=seconds};
            }
            for(int i=1;i<=raw.Bills.Length;i++)
                if(Read<JsonElement>(Path.Combine(folder,$"request-{i}.json")).GetProperty("usage").GetProperty("tokens").GetInt64()!=raw.Bills[i-1])
                    throw new InvalidDataException("Token drift.");
            if(scoped && raw.Bills.Length==0)throw new InvalidDataException("Independent request required.");
            if(recorded)
            {
                var revision=Read<RepositoryRepairRun>(Path.Combine(root,"development",id,reuse?"scope":"binding","run.json"));
                if(revision.Id!=id || revision.Seconds<raw.Seconds || !revision.Bills.SequenceEqual(raw.Bills) ||
                   !reuse && revision.Validation.PatchHash!=raw.Validation.PatchHash)
                    throw new InvalidDataException("Revision evidence mismatch.");
                return revision;
            }
            if(scoped || blind || !preflight && rows.Take(10).All(t=>t.Id!=id))return raw;
            var saved=(preflight ? new[]{binding?"paired":"verified"} : new[]{"replay","supplement"}).Select(p=>Path.Combine(root,p,suffix,"run.json")).Single(File.Exists);
            var replay=Read<RepositoryRepairRun>(saved);
            if(!(binding && reuse) && replay.Validation.PatchHash!=raw.Validation.PatchHash || replay.Seconds<raw.Seconds ||
                !replay.Bills.SequenceEqual(raw.Bills))throw new InvalidDataException("Replay drift.");
            return replay;
        }
        bool[] Bits(RepositoryRepairRun run)
        {
            var v=run.Validation;
            var expected=reference.GetProperty(run.Id).GetProperty("before").Deserialize<bool[]>()!;
            string Hash(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
            if(v.BaseCommit!=rows.Single(t=>t.Id==run.Id).Plan.BaseCommit ||
               Hash(Path.Combine(v.Directory,"candidate.diff"))!=v.PatchHash)throw new InvalidDataException("Source drift.");
            var logs=v.Checks.Select(x=>Read<JsonElement>(x.LogPath)).ToArray();
            if(logs.Length!=2 || logs[0].GetProperty("exitCode").GetInt32()!=10 ||
               !JsonSerializer.Deserialize<bool[]>(logs[0].GetProperty("output").GetString()!)!.SequenceEqual(expected))
                throw new InvalidDataException("Baseline drift.");
            var status=logs[1].GetProperty("exitCode").GetInt32();
            // Reviewed load-time exception: the proposed Ruby class made fullname private.
            // Other harness errors remain incomplete and cannot enter scoring.
            if(!preflight && status==1 && v.PatchHash=="8BDA236C8BEA630EBFF551443871FB86E37099AE9C0D0BF07B8A750BF61332F0" &&
                logs[1].GetProperty("output").GetString()!.Contains("lang/ruby/lib/avro.rb:57"))return new bool[expected.Length];
            var bits=JsonSerializer.Deserialize<bool[]>(logs[1].GetProperty("output").GetString()!)!;
            if(bits.Length!=expected.Length || status!=(bits.All(x=>x)?0:10)) throw new InvalidDataException("Check drift.");
            return bits;
        }
        var policyPin=pin;
        if(extension)
        {
            if(!memory || !paired || parent=="main")throw new InvalidDataException("Transfer requires prior activation.");
            var origin=Read<JsonElement>(Path.Combine(root,"training.json")).GetProperty("origin");
            if(origin.GetProperty("run").GetString()!=parent)throw new InvalidDataException("Unknown parent.");
            policyPin=origin.GetProperty("manifest").GetString()!;
        }
        var adapter=memory?new RepositoryCampaign(policyPin,Load,Bits,coordinated:true):new RepositoryCampaign(pin,Load,Bits,preflight,binding,scoped,paired && !flow,flow);
        var store=new HarnessBundleStore(Path.Combine(root,"policy-store"));
        var engine=new HarnessEvolutionEngine(store,adapter,adapter);
        var tasks=rows.Select(t=>new HarnessEvaluationTask(t.Id,t.Problem)).ToArray();
        if(tasks.Length!=14)throw new InvalidDataException();
        var ids=rows.Select(t=>t.Plan.BaseCommit).ToArray();
        if(parent=="main")
        {
            if(await store.GetActiveAsync("repository-repair")==null)
                await store.ActivateAsync(await store.ImportAsync(adapter.Policy(false)),0,"Frozen baseline");
            var plan=new HarnessEvolutionPlan("repository-repair",pin,pin,tasks[..10],tasks[10..12]){
                ValidationEvidenceIds=ids[10..12],Repeats=1,MaximumRounds=1,MaximumTaskExecutions=24,
                MaximumCampaignTokens=3000000,MaximumCampaignCost=null,Currency="PLAN",Timeout=TimeSpan.FromHours(1),
                Gates=new(){MinimumDevelopmentQualityGain=.05m,MaximumDurationRatio=1.5m,MaximumTokenRatio=1.25m,RequireCostMetrics=false}};
            if(tasks[..10].Count(t=>!Bits(Load(t.Id,false)).All(x=>x))<3)throw new InvalidDataException("Insufficient development failures.");
            Console.WriteLine(JsonSerializer.Serialize(await engine.RunAsync(plan)));
        }
        else
        {
            var transfer=tasks[12..];
            Console.WriteLine(JsonSerializer.Serialize(await engine.EvaluateTransferAsync(parent,"development",pin+"-transfer",pin,
                transfer,ids[12..],transfer.ToDictionary(t=>t.Id,t=>t.Id))));
        }
    }
}
