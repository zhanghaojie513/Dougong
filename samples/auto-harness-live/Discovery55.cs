using System.Diagnostics;
using System.Text.Json;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

sealed class Discovery55(string root,string phase) : IRepositorySandbox,IChatClient
{
    int sequence;
    string Key => $"{phase}-{++sequence:D2}";
    async Task<JsonElement> Bridge(object input,CancellationToken ct)
    {
        var start = new ProcessStartInfo("python3.12")
        {
            ArgumentList = { Path.Combine(root,"samples/auto-harness-live/discovery55/bridge.py") },
            RedirectStandardInput = true, RedirectStandardOutput = true
        };
        using var process = Process.Start(start)!;
        using var cancel = ct.Register(() => { if(!process.HasExited) process.Kill(true); });
        await process.StandardInput.WriteAsync(JsonSerializer.Serialize(input));
        process.StandardInput.Close();
        var raw = await process.StandardOutput.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        if(process.ExitCode!=0) throw new InvalidDataException("Sandbox or model bridge failed.");
        return JsonSerializer.Deserialize<JsonElement>(raw);
    }

    public async Task<RepositoryTestReplay> ReplayAsync(HarnessEvaluationTask task,string? change,CancellationToken ct) =>
        (await Bridge(new { op="run",id=task.Id,change },ct)).Deserialize<RepositoryTestReplay>()!;
    static long Bill(JsonElement o) => o.GetProperty("input").GetInt64()+o.GetProperty("output").GetInt64();
    public async Task<RepositoryAttempt> GenerateAsync(HarnessEvaluationRequest request,CancellationToken ct)
    {
        var key=Key;
        var guidance=string.Join("\n",request.Bundle.Assets.Where(a=>a.Kind==HarnessAssetKind.SystemPrompt).Select(a=>a.Content));
        var r=await Bridge(new { op="edit",key,id=request.Task.Id,guidance },ct);
        Console.WriteLine(JsonSerializer.Serialize(new {key,id=request.Task.Id,request.TrialId,request.Version.ContentHash,r}));
        return new(r.GetProperty("change").GetString(),new(Bill(r),null,"USD"));
    }
    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,ChatOptions? options=null,CancellationToken cancellationToken=default)
    {
        var key=Key;
        var r=await Bridge(new {op="plan",key,system=messages.First().Text,data=messages.Last().Text},cancellationToken);
        Console.WriteLine(JsonSerializer.Serialize(new {key,plan=Bill(r)}));
        return new(new ChatMessage(ChatRole.Assistant,r.GetProperty("text").GetString())){Usage=new(){TotalTokenCount=Bill(r)}};
    }
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,ChatOptions? options=null,CancellationToken cancellationToken=default) => throw new NotSupportedException();
    public object? GetService(Type serviceType,object? serviceKey=null)=>null;
    public void Dispose(){}

    public static async Task Start(string root,string phase)
    {
        if(phase is not ("sdk" or "control" or "frozen")) throw new ArgumentException(nameof(phase));
        string dir=Path.Combine(root,"artifacts/transfer55/campaign");
        var tasks=JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllText(Path.Combine(root,"samples/auto-harness-live/discovery55/tasks.json")))!;
        var jobs=tasks.Select((t,i)=>new HarnessEvaluationTask(i.ToString(),t.GetProperty("title").GetString()!)).ToArray();
        var store=new HarnessBundleStore(Path.Combine(dir,"store"));
        var host=new Discovery55(root,phase);
        var evaluator=new RepositoryEvidenceEvaluator(host);
        const string name="discovery55";
        var bundle=new HarnessBundle(name,[
            new(HarnessAssetKind.SystemPrompt,"main","Repair the root cause and preserve unrelated behavior."),
            new(HarnessAssetKind.ContextPolicy,"context",JsonSerializer.Serialize(new HarnessContextPolicy(64000,4096))),
            new(HarnessAssetKind.ToolPolicy,"tools",JsonSerializer.Serialize(new HarnessToolPolicy([]))),
            new(HarnessAssetKind.CompletionCheck,"checks",JsonSerializer.Serialize(new HarnessCompletionPolicy(["behavior"])))]);
        var initial=await store.ImportAsync(bundle);
        if(phase=="sdk")
        {
            await store.ActivateAsync(initial,0,"study baseline");
            var plan=new HarnessEvolutionPlan(name,"reserved55","pytest55",jobs[..4],jobs[4..])
            {
                Repeats=1,MaximumRounds=3,MaximumCampaignCost=null,Gates=new(){RequireCostMetrics=false},
                ValidationEvidenceIds=tasks.Skip(4).Select(t=>t.GetProperty("base").GetString()!).ToArray(),
                TaskDomains=jobs.ToDictionary(t=>t.Id,t=>"repo-"+t.Id)
            };
            var result=await AutoHarness.ForRepository(store,host,host,u=>new(u.TotalTokenCount,null,"USD"),Path.Combine(dir,"delivery")).OptimizeAsync(plan);
            Console.WriteLine(result.Evaluation);
            var journal=await store.ReadRunJournalAsync(result.Evaluation.RunId);
            await File.WriteAllTextAsync(Path.Combine(dir,"journal.json"),journal.GetRawText());
            return;
        }
        var version=initial;
        if(phase=="frozen")
        {
            var log=JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(dir,"journal.json")));
            var round=log.GetProperty("rounds").EnumerateArray().Last(r=>r.GetProperty("version").ValueKind==JsonValueKind.Object);
            version=round.GetProperty("version").Deserialize<HarnessBundleVersion>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        }
        foreach(var task in jobs)
        {
            var trial=Guid.NewGuid().ToString("N");
            var result=await evaluator.EvaluateAsync(new(phase,trial,task,version,await store.ReadAsync(version)),default);
            Console.WriteLine(JsonSerializer.Serialize(result));
        }
    }
}
