using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Dougong.Evolution;

// Isolated validation with the already-frozen binding policy and a disjoint reserve.
internal static class ThriftReserve
{
    const string Second="99324CA331576237103EA4F4A84619CDBAB44B1F8C3CE59C4FBE568195EEF19A";
    const string First="12BD4DB7688BA69DF76B52BF4D2CDA8E3A3B548C49E88F547BA3BDA51E26C4EA";
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    static T Read<T>(string f)=>JsonSerializer.Deserialize<T>(File.ReadAllBytes(f),Json)!;
    static string Hash(string f)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)));
    static string Live(string d,string pin,string mode)=>Directory.GetDirectories(Path.Combine(d,".dougong-desktop","auto-harness","service"))
        .Select(p=>Path.Combine(p,mode,pin)).Single(Directory.Exists);
    internal static async Task Run(string root,string stage)
    {
        var Pin=Hash(Path.Combine(root,"batch.json"));
        var final=Pin=="32114221ED0C7C1F1535E6FDC9EF4FD572D920CF2F87B2B08401F79E10999A42";
        var prior=Path.GetFullPath(Path.Combine(root,"..","thrift-01"));
        root=Path.GetFullPath(root);
        if(!final && Pin!=Second || Hash(Path.Combine(prior,"batch.json"))!=First ||
           Hash(Path.Combine(root,"reference.json"))!=(final?"D0D985B9AE10E6496CBD84486CE39355F5B95F49525877265764BAB74ED1640C":"F7A6E4589426FDD98B7055881E536A563A49F14244E7AFAB8AA6A5AB7B187844") ||
           Hash(Path.Combine(root,"design.json"))!=(final?"A88B2484168C301E2EB70640BDC979E04391269A3CF9BCF291929DF39181127D":"974F9FABB73273365A3579DE839580D5616BB115A055D5EB15C4D0E4E8C9921A") ||
           Hash(Path.Combine(prior,"binding-design.json"))!="D8A053B2E524CC23633AC89BF25A5E2F294C12A02D313ACC33717C8A057D2394")
            throw new InvalidDataException("Reserve drift.");
        var batch=Read<RepositoryRepairBatch>(Path.Combine(root,"batch.json"));
        var expected=Read<JsonElement>(Path.Combine(root,"reference.json"));
        var tasks=batch.Tasks.Select(t=>new HarnessEvaluationTask(t.Id,t.Problem)).ToArray();
        var ids=batch.Tasks.Select(t=>t.Plan.BaseCommit).ToArray();
        string FileOf(string id,bool candidate)=>Path.Combine(root,"paired",id,candidate?"preflight":"control","run.json");
        RepositoryRepairRun Raw(string id,bool candidate)
        {
            bool dev=tasks.Take(10).Any(t=>t.Id==id);
            var p=Path.Combine(Live(dev?prior:root,dev?First:Pin,!dev && !final && candidate?"repository-binding":"repository"),id,"candidate");
            var run=Read<RepositoryRepairRun>(Path.Combine(p,"run.json"));
            if(!run.Reuse || run.Id!=id || run.Bills.Length==0)throw new InvalidDataException("Unexpected record.");
            for(int i=0;i<run.Bills.Length;i++)
                if(Read<JsonElement>(Path.Combine(p,$"request-{i+1}.json")).GetProperty("usage").GetProperty("tokens").GetInt64()!=run.Bills[i])
                    throw new InvalidDataException("Request drift.");
            return run;
        }
        if(stage=="verify")
        {
            // Preserve -I and the original script pin. Explicitly expose only the sibling module directory.
            const string bootstrap="import sys,runpy;sys.argv=sys.argv[1:];sys.path.insert(0,sys.argv[0].rsplit('/',1)[0]);runpy.run_path(sys.argv[0],run_name='__main__')";
            foreach(var t in batch.Tasks[10..12])
            foreach(bool candidate in new[]{false,true})
            {
                var dest=FileOf(t.Id,candidate);
                if(File.Exists(dest))throw new InvalidDataException("Duplicate verification.");
                var r=Raw(t.Id,candidate);
                var old=r.Validation;
                if(old.Outcome!=SdkPatchValidationOutcome.Incomplete || old.Checks.Count!=1 ||
                   !Read<JsonElement>(old.Checks[0].LogPath).GetProperty("output").GetString()!.Contains("No module named 'verify'"))
                    throw new InvalidDataException("Unexpected baseline failure.");
                var check=t.Plan.Checks.Single();
                var plan=t.Plan with {Checks=[check with {Arguments=["-IB","-c",bootstrap,..check.Arguments.Skip(1)]}]};
                var sw=Stopwatch.StartNew();
                var v=await new SdkPatchValidator(Path.GetDirectoryName(dest)!).ValidateAsync(plan,File.ReadAllText(Path.Combine(old.Directory,"candidate.diff")));
                if(v.PatchHash!=old.PatchHash || v.Checks.Count!=2)throw new InvalidDataException(v.Reason);
                File.WriteAllBytes(dest,JsonSerializer.SerializeToUtf8Bytes(r with {Seconds=r.Seconds+(decimal)sw.Elapsed.TotalSeconds,Validation=v},Json));
                Console.WriteLine($"{t.Id} candidate={candidate} {v.Outcome}");
            }
            return;
        }
        RepositoryRepairRun Load(string id,bool candidate)
        {
            var raw=Raw(id,candidate);
            if(!final && tasks.Skip(12).Any(t=>t.Id==id))return raw;
            var file=FileOf(id,candidate);
            var r=Read<RepositoryRepairRun>(file);
            if(final)
            {
                if(!candidate && r.Validation.PatchHash!=raw.Validation.PatchHash)throw new InvalidDataException("Control drift.");
            }
            else if(tasks.Take(10).Any(t=>t.Id==id))
            {
                if(Hash(file)!=Hash(Path.Combine(prior,Path.GetRelativePath(root,file))))throw new InvalidDataException("Development changed.");
            }
            else if(r.Validation.PatchHash!=raw.Validation.PatchHash)throw new InvalidDataException("Proposal drift.");
            if(!r.Bills.SequenceEqual(raw.Bills) || r.Seconds<raw.Seconds)throw new InvalidDataException("Resource drift.");
            return r;
        }
        bool[] Bits(RepositoryRepairRun run)
        {
            var v=run.Validation;
            if(v.BaseCommit!=batch.Tasks.Single(t=>t.Id==run.Id).Plan.BaseCommit || Hash(Path.Combine(v.Directory,"candidate.diff"))!=v.PatchHash)
                throw new InvalidDataException("Source drift.");
            var logs=v.Checks.Select(c=>Read<JsonElement>(c.LogPath)).ToArray();
            bool[] Parse(int i)=>JsonSerializer.Deserialize<bool[]>(logs[i].GetProperty("output").GetString()!)!;
            var before=expected.GetProperty(run.Id).GetProperty("before").Deserialize<bool[]>()!;
            if(logs.Length!=2 || !Parse(0).SequenceEqual(before) || logs[0].GetProperty("exitCode").GetInt32()!=10)
                throw new InvalidDataException("Baseline drift.");
            var bits=Parse(1);
            if(bits.Length!=before.Length || logs[1].GetProperty("exitCode").GetInt32()!=(bits.All(x=>x)?0:10))
                throw new InvalidDataException("Check drift.");
            return bits;
        }
        var adapter=new RepositoryCampaign(Pin,Load,Bits,true,true);
        var store=new HarnessBundleStore(Path.Combine(root,"policy-store"));
        var engine=new HarnessEvolutionEngine(store,adapter,adapter);
        if(stage=="main")
        {
            if(tasks.Take(10).Count(t=>!Bits(Load(t.Id,false)).All(x=>x))<3)throw new InvalidDataException("Insufficient failures.");
            if(await store.GetActiveAsync("repository-repair")==null)
                await store.ActivateAsync(await store.ImportAsync(adapter.Policy(false)),0,"Frozen historical policy");
            var plan=new HarnessEvolutionPlan("repository-repair",Pin,Pin,tasks[..10],tasks[10..12]){
                ValidationEvidenceIds=ids[10..12],Repeats=1,MaximumRounds=1,MaximumTaskExecutions=24,
                MaximumCampaignTokens=3000000,MaximumCampaignCost=null,Currency="PLAN",Timeout=TimeSpan.FromHours(1),
                Gates=new(){MinimumDevelopmentQualityGain=.05m,MaximumDurationRatio=1.5m,MaximumTokenRatio=1.25m,RequireCostMetrics=false}};
            Console.WriteLine(JsonSerializer.Serialize(await engine.RunAsync(plan)));
        }
        else Console.WriteLine(JsonSerializer.Serialize(await engine.EvaluateTransferAsync(stage,"development",Pin+"-transfer",Pin,
            tasks[12..],ids[12..],tasks[12..].ToDictionary(t=>t.Id,t=>t.Id))));
    }
}
