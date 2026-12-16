using System.Diagnostics;
using System.Xml.Linq;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dougong.Agent;
using Dougong.Ai;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

var repo = new DirectoryInfo(AppContext.BaseDirectory);
while (repo!=null && !File.Exists(Path.Combine(repo.FullName,"Dougong.slnx"))) repo=repo.Parent;
if(repo==null) throw new DirectoryNotFoundException();
if (args is ["service",var deployment,var phase])
{
    if(phase.StartsWith("changelog",StringComparison.Ordinal)) await ChangelogAcceptance.Run(repo.FullName,deployment,phase);
    else await ServiceAcceptance.Run(repo.FullName,deployment,phase);
    return;
}
if (args is ["continuous-accept",var acceptancePhase])
{
    await ContinuousAcceptance.RunAsync(repo.FullName,acceptancePhase);
    return;
}
if (args is ["monitor" or "monitor-once",var rootPath,var bundleName])
{
    using var stop=new CancellationTokenSource();
    Console.CancelKeyPress+=(_,eventArgs)=>{eventArgs.Cancel=true;stop.Cancel();};
    try { await MonitorHost.RunAsync(rootPath,bundleName,args[0]=="monitor-once",stop.Token); }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    return;
}
if (args is ["source-deliver",var validationDirectory,var remoteTip])
{
    await SourceRepair.DeliverAsync(repo.FullName,validationDirectory,remoteTip);
    return;
}
if (args is ["source-check",_] or ["source-draft",_,_])
{
    await SourceRepair.RunAsync(repo.FullName,args[1],args.Length==3 ? args[2] : null);
    return;
}
var artifacts=Path.Combine(repo.FullName,"artifacts");
if (args is ["transfer-verify",var parentRun])
{
    await Transfer.VerifyAsync(artifacts,parentRun);
    return;
}
if (args is ["transfer-prepare"] or ["transfer-run"])
{
    await Transfer.RunAsync(artifacts,args[0]=="transfer-prepare");
    return;
}
var docs=args is ["docs-check"] or ["docs-run"];
var targets=docs ? new[]{"Acp.AcpSession","HostProtocol.ToolCallItem","Hosting.KernelAgentHost","Evolution.SkillVersion"} :
    new[]{"Agent","Ai","Kernel","Mcp"};
var files=targets.ToDictionary(x=>x,x=>docs
    ? Path.Combine(repo.FullName,"src","Dougong."+x.Split('.')[0],"bin","Release","net11.0","Dougong."+x.Split('.')[0]+".xml")
    : Directory.GetFiles(Path.Combine(artifacts,"final"),$"Dougong.{x}.*.nupkg").Single());
var inputs=files.ToDictionary(k=>k.Key,k=>Manifest.Read(k.Value,k.Key));
HarnessEvaluationTask Export(string component)=>new(component,docs
    ? $"Export the complete member index for Dougong.{component} from the installed XML documentation. Return the tool's JSON object unchanged with all member signatures, documentation text and source digest for indexing."
    : $"Export the complete integrity manifest for Dougong.{component} from the local release archive. Return the tool's JSON object unchanged, including every file, length and digest. This will be parsed as JSON by a release job.");
var tool=docs?"read_api_index":"inspect_package";
var plan=new HarnessEvolutionPlan(docs?"api-export":"release-export",docs?"api-docs-v1":"package-integrity-v1",docs?"xml-v1":"archive-v1",
    [Export(targets[0]),Export(targets[1])],[Export(targets[2]),Export(targets[3])])
{
    ValidationEvidenceIds=targets.Skip(2).Select(t=>inputs[t].GetProperty("sha512").GetString()!).ToArray(),
    Repeats=1,MaximumRounds=1,MaximumTaskExecutions=8,MaximumCampaignCost=null,MaximumCampaignTokens=3_000_000,
    Currency="PLAN",Timeout=TimeSpan.FromHours(1), Promotion=HarnessPromotionMode.Automatic,
    Gates=new(){MinimumDevelopmentQualityGain=.05m,MaximumDurationRatio=1.5m,MaximumTokenRatio=1.25m,RequireCostMetrics=false}
};
if(args is ["check"] or ["docs-check"])
{
    foreach(var input in inputs) Console.WriteLine($"{input.Key}: {input.Value.GetProperty("entries").GetArrayLength()} entries");
    return;
}
if(args is not (["run"] or ["docs-run"])) throw new ArgumentException("Use check or run.");
var config=ChatClientFactory.FromEnvironment()??throw new InvalidOperationException("Provider missing.");
if(config.Protocol!=ChatProtocol.AnthropicMessages || config.Model!="mimo-v2.6-flash" || string.IsNullOrWhiteSpace(config.ApiKey))
    throw new InvalidOperationException("Expected configured Flash Anthropic provider.");
var root=Path.Combine(artifacts,"auto-harness-sdk",docs?"api-v1":"release-v1");
Directory.CreateDirectory(root);
using var claim=new FileStream(Path.Combine(root,"run.claim"),FileMode.CreateNew,FileAccess.Write,FileShare.None);
var snapshots=Directory.CreateDirectory(Path.Combine(root,"inputs"));
foreach(var target in targets)
{
    var path=Path.Combine(snapshots.FullName,Path.GetFileName(files[target]));
    File.Copy(files[target],path);
    if(!JsonElement.DeepEquals(inputs[target],Manifest.Read(path,target))) throw new InvalidDataException("Snapshot mismatch");
    files[target]=path;
}
var store=new HarnessBundleStore(Path.Combine(root,"isolated"));
var original=await store.ImportAsync(new(plan.BundleName,[
    new(HarnessAssetKind.SystemPrompt,"main","Use local tools for export data. Fulfill the requested export format precisely."),
    new(HarnessAssetKind.ContextPolicy,"context",JsonSerializer.Serialize(new HarnessContextPolicy(128000,8192))),
    new(HarnessAssetKind.ToolPolicy,"tools",JsonSerializer.Serialize(new HarnessToolPolicy([tool]))),
    new(HarnessAssetKind.CompletionCheck,"checks",JsonSerializer.Serialize(new HarnessCompletionPolicy(["source","json","integrity"])))
]));
await store.ActivateAsync(original,0,"Initial release workflow");
await File.WriteAllTextAsync(Path.Combine(root,"plan.json"),JsonSerializer.Serialize(new {plan,original,inputs,config.Model,
    runner=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(Program).Assembly.Location))),
    sdk=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(AutoHarness).Assembly.Location)))}));
using var http=new HttpClient(new Wire());
using var client=ChatClientFactory.Create(config,http);
var host=new ReleaseHost(root,client,files,inputs,tool);
var engine=new AutoHarness(store,client,host,Usage.Measure,Path.Combine(root,"delivery"));
var result=await engine.OptimizeAsync(plan,[tool]);
await File.WriteAllTextAsync(Path.Combine(root,"result.json"),JsonSerializer.Serialize(result));
Console.WriteLine(JsonSerializer.Serialize(new{result.Evaluation,result.PackageHash,result.Activation}));
if (result.Activation!=null)
{
    var pinned=await store.BindSessionAsync("post-activation",plan.BundleName);
    if(pinned.Binding.Version!=result.Evaluation.Candidate) throw new InvalidDataException("Binding mismatch.");
}

static class Manifest
{
    internal static JsonElement Read(string path,string component)
    {
        if (Path.GetExtension(path)==".json")
            return JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(path));
        if(Path.GetExtension(path)==".xml")
        {
            var type="Dougong."+component;
            var bytes=File.ReadAllBytes(path);
            var document=XDocument.Load(new MemoryStream(bytes));
            var members=document.Descendants("member")
                .Where(m=>m.Attribute("name")!.Value is var id && (id.StartsWith("M:"+type+".",StringComparison.Ordinal) ||
                    id.StartsWith("P:"+type+".",StringComparison.Ordinal)))
                .Select(m=>new {signature=m.Attribute("name")!.Value,
                    documentation=string.Join(" ",m.Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries))}).ToArray();
            if(members.Length==0) throw new InvalidDataException("Missing member documentation");
            return JsonSerializer.SerializeToElement(new {type,sha512=Convert.ToBase64String(SHA512.HashData(bytes)),entries=members});
        }
        using var zip=ZipFile.OpenRead(path);
        var entries=zip.Entries.OrderBy(e=>e.FullName,StringComparer.Ordinal).Select(entry=>{
            using var content=entry.Open();
            return new { path=entry.FullName, bytes=entry.Length, sha256=Convert.ToHexString(SHA256.HashData(content)) };
        }).ToArray();
        using var stream=File.OpenRead(path);
        return JsonSerializer.SerializeToElement(new { package=Path.GetFileName(path),sha512=Convert.ToBase64String(SHA512.HashData(stream)),entries });
    }
}
sealed class ReleaseHost(string root,IChatClient client,Dictionary<string,string> files,Dictionary<string,JsonElement> inputs,string tool) : IHarnessBundleEvaluator
{
    public async Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest r,CancellationToken ct)
    {
        var directory=Path.Combine(root,"trials",r.TrialId);
        var store=new HarnessBundleStore(directory);
        if(await store.ImportAsync(r.Bundle,ct)!=r.Version) throw new InvalidDataException();
        await store.ActivateAsync(r.Version,0,"Isolated evaluation",ct);
        var session=await store.BindSessionAsync(r.TrialId,r.Bundle.Name,ct);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(420));
        var meter=new Usage(client);
        var watch=Stopwatch.StartNew();
        var run=await session.RunWorkflowAsync(new(r.TrialId,"export",[],r.Task.Prompt,12),meter,
            [new Inspector(tool,new() { [r.Task.Id]=files[r.Task.Id] })],new Approve(),authorizeOutput:result=>result.ToolId==tool,ct:deadline.Token);
        watch.Stop();
        var trace=run.Trace;
        var expected=inputs[r.Task.Id];
        bool source=trace.Calls.Count==1 && trace.Calls[0].Outcome==ToolCallOutcome.Succeeded &&
            trace.Calls[0].ContentHash==Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(expected.GetRawText())));
        bool json=false, integrity=false;
        try
        {
            using var parsed=JsonDocument.Parse(run.Output);
            json=parsed.RootElement.ValueKind==expected.ValueKind;
            integrity=JsonElement.DeepEquals(parsed.RootElement,expected);
        }
        catch(JsonException){}
        HarnessCheckResult[] checks=[new("source",source,r.TrialId),new("json",json,r.TrialId),new("integrity",integrity,r.TrialId)];
        var pass=session.AcceptCompletion(trace.Outcome,checks);
        var complete=trace.Outcome==AgentRunOutcome.Completed && meter.Bills.Count==trace.Requests && trace.Requests>0;
        await File.WriteAllTextAsync(Path.Combine(directory,"report.json"),JsonSerializer.Serialize(new{r.Task.Id,r.Version,run,meter.Bills,checks}),ct);
        Console.WriteLine($"{r.Task.Id} source={source} json={json} integrity={integrity} output={trace.ProjectedTool??"model"} calls={trace.Requests}");
        return new(complete,pass,checks,new(pass?1:0,(decimal)watch.Elapsed.TotalSeconds,
            new(complete?meter.Bills.Sum():null,null,"PLAN")),
            string.Join(", ",checks.Where(c=>!c.Passed).Select(c=>c.Name+" failed")),r.TrialId)
            {ExecutionEvidence=JsonSerializer.SerializeToElement(new{trace})};
    }
}
sealed class Inspector(string tool,Dictionary<string,string> files) : IAgentTool
{
    public ToolDescriptor Descriptor {get;}=new(tool,tool,"2",
        files.Values.All(f=>f.EndsWith(".json",StringComparison.Ordinal)) ? "Read the complete recorded JSON for a dataset. Select its key as component." :
        tool=="inspect_package"?"Read the release manifest for the selected component.":"Read documented methods and properties for the selected component.",
        JsonSerializer.SerializeToElement(new{type="object",properties=new{component=new{type="string",@enum=files.Keys.ToArray()}},required=new[]{"component"},additionalProperties=false}));
    public ToolExecutionPlan DescribeExecution(JsonElement args)=>ToolExecutionPlan.Serial;
    public ToolPermission DescribePermission(JsonElement args)=>new(ToolAccess.Read,true,files.Values.ToArray(),[],[]);
    public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation,CancellationToken ct)
        {
        var name=invocation.Arguments.GetProperty("component").GetString()!;
        return ValueTask.FromResult(new AgentToolResult(Manifest.Read(files[name],name)));
    }
}
sealed class Approve : IToolApprover
{
    public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest r,CancellationToken ct=default)
        => ValueTask.FromResult(ToolApprovalDecision.Allow("Only local inventory is registered"));
}
sealed class Wire() : DelegatingHandler(new SocketsHttpHandler())
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        var body=JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
        body["thinking"]=new JsonObject{["type"]="disabled"};
        if (body["tools"] is JsonArray { Count: 1 } tools && tools[0]?["name"]?.GetValue<string>() == "propose_edits")
            body["tool_choice"] = new JsonObject { ["type"]="tool", ["name"]="propose_edits" };
        request.Content.Dispose();
        request.Content=new StringContent(body.ToJsonString(),Encoding.UTF8,"application/json");
        return await base.SendAsync(request,ct);
    }
}
sealed class Usage(IChatClient client):DelegatingChatClient(client)
{
    internal List<long> Bills {get;}=[];
    private int requests;
    internal static HarnessResourceUsage Measure(UsageDetails u)=>new(checked(u.InputTokenCount+u.OutputTokenCount+
        (u.CachedInputTokenCount??0)+(u.AdditionalCounts?.GetValueOrDefault("anthropic.cache_creation_input_tokens")??0)),null,"PLAN");
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options=null,[EnumeratorCancellation] CancellationToken cancellationToken=default)
    {
        if(++requests>12) throw new InvalidOperationException("Request budget exhausted.");
        await foreach(var update in base.GetStreamingResponseAsync(messages,options,cancellationToken))
        {
            if(update.AdditionalProperties?["dougong.terminal-signal"] is true)
                Bills.Add(Measure(update.Contents.OfType<UsageContent>().Single().Details).Tokens??throw new InvalidDataException("Missing usage."));
            yield return update;
        }
    }
}
