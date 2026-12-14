using System.Text.Json;
using Dougong.Agent;
using Microsoft.Extensions.AI;
namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    private static string? FinalRequestCalibrationDirectory;
    private static IAgentTool FinalGate(IAgentTool tool,RepairState state)=>state.FinalRequestOnly?new FinalRequestTool(tool,state):tool;
    private static void ConfigureFinalRequest(RepairState state,int call,ChatOptions options)
    {
        if (state.ReadFirst) state.DeclaredAction = state.ActionName;
        state.SourceValidationPhase = NeedsSourceValidation(state);
        if(state.FinalRequestOnly&&(call>=state.SubmitAtRequest||state.SubmissionPhase))
        {
            var declarations=options.ReadToolDeclarations().Where(t=>t.Id=="submit_source").ToArray();
            if(declarations.Length!=1)throw new InvalidDataException("Final request requires exactly one submit tool");
            options.Attach(declarations);
            if (state.SubmitAfterSeconds != int.MaxValue) options.MaxOutputTokens = 256;
        }
        else if (state.Directed)
        {
            var edit = options.ReadToolDeclarations().Single(t=>t.Id==state.ActionName);
            options.Attach([edit]);
        }
        else if (state.SourceValidationPhase)
        {
            var declarations = options.ReadToolDeclarations().Where(t => t.Id == "verify_examples").ToArray();
            if (declarations.Length != 1) throw new InvalidDataException("Source verification phase requires exactly one public verification tool");
            options.Attach(declarations);
            options.MaxOutputTokens = 256;
        }
    }
    private sealed class FinalRequestTool(IAgentTool inner,RepairState state):IAgentTool
    {
        public ToolDescriptor Descriptor=>inner.Descriptor;
        public ToolPermission DescribePermission(JsonElement args)=>inner.DescribePermission(args);
        public ToolExecutionPlan DescribeExecution(JsonElement args)=>inner.DescribeExecution(args);
        public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation,CancellationToken ct)=>
            state.TransactionalActions && (inner.Descriptor.Id != state.ActionName || state.ReadFirst && state.DeclaredAction != state.ActionName)
            ? ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new { error="wrong-action", expected=state.ActionName })))
            : (state.CurrentRequest>=state.SubmitAtRequest||state.SubmissionPhase)&&inner.Descriptor.Id!="submit_source"
            ?ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new{error="final-request-submit-only",sourceUnchanged=true,hint="Only independent submit_source is permitted; submission is not success."})))
            :inner.ExecuteAsync(invocation,ct);
    }
    internal static async Task<int> CheckFinalRequestAsync(CancellationToken ct)
    {
        var repo=new DirectoryInfo(AppContext.BaseDirectory);while(repo is not null&&!File.Exists(Path.Combine(repo.FullName,"Dougong.slnx")))repo=repo.Parent;if(repo is null)throw new IOException("Repository missing");
        var dir=Path.Combine(repo.FullName,"artifacts","evolution",DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-final-request-check-"+Guid.NewGuid().ToString("N")[..8]);Directory.CreateDirectory(dir);FinalRequestCalibrationDirectory=dir;Console.WriteLine("FINAL REQUEST CHECK: "+dir);
        var checks=new List<Check>();
        foreach(var enabled in new[]{false,true})
        {
            var path=Path.Combine(dir,enabled?"guarded":"current");Directory.CreateDirectory(path);var state=new RepairState(path){FinalRequestOnly=enabled};var capture=new WorkflowCaptureClient();
            var declarations=new[]{new FinalProbe("read_file").Descriptor,new FinalProbe("skill").Descriptor,new FinalProbe("submit_source").Descriptor};
            using var client=new RecordingClient(capture,path,n=>{state.CurrentRequest=n;return "unchanged";},(n,o)=>ConfigureFinalRequest(state,n,o));
            for(int n=1;n<=12;n++)
            {
                var options=new ChatOptions().Attach(declarations);
                if(n%2==1)await client.GetResponseAsync([new(ChatRole.User,"task")],options,ct);
                else await foreach(var _ in client.GetStreamingResponseAsync([new(ChatRole.User,"task")],options,ct)){}
            }
            var requests=Enumerable.Range(1,12).Select(n=>JsonDocument.Parse(File.ReadAllText(Path.Combine(path,$"request-{n:D2}.json")))).ToArray();
            checks.Add(new((enabled?"guarded":"current")+"-first-eleven-unchanged",requests.Take(11).All(d=>d.RootElement.GetProperty("Tools").GetArrayLength()==3),"No tool loss before final request"));
            checks.Add(new((enabled?"guarded":"current")+"-last-declarations",requests[11].RootElement.GetProperty("Tools").GetArrayLength()==(enabled?1:3),"Final request filtered only in experimental arm"));
            checks.Add(new((enabled?"guarded":"current")+"-duplicate-declarations-match",requests.All(d=>JsonElement.DeepEquals(d.RootElement.GetProperty("Tools"),d.RootElement.GetProperty("AdditionalProperties").GetProperty(ToolDeclarations.OptionsKey))),"Recorded and sent declarations share one table"));
            foreach(var d in requests)d.Dispose();
        }
        var work=Path.Combine(dir,"dispatch");Directory.CreateDirectory(work);var guarded=new RepairState(work){FinalRequestOnly=true};
        foreach(var name in new[]{"read_file","replace_lines","verify_examples","build","skill","submit_source"})
        {
            var probe=new FinalProbe(name);var tool=FinalGate(probe,guarded);guarded.CurrentRequest=11;await tool.ExecuteAsync(new("before",name,JsonSerializer.SerializeToElement(new{})),ct);guarded.CurrentRequest=12;
            var result=await tool.ExecuteAsync(new("last",name,JsonSerializer.SerializeToElement(new{})),ct);
            checks.Add(new("execution-gate-"+name,probe.Calls==(name=="submit_source"?2:1)&& (name=="submit_source"||result.Content.GetProperty("error").GetString()=="final-request-submit-only"),"No hidden execution side effects; submit remains available"));
        }
        var source="class C{}";guarded.LastPassHash=Program.Hash(source);checks.Add(new("existing-hash-binding",guarded.LastPassHash==Program.Hash(source)&&guarded.LastPassHash!=Program.Hash(source+"// edit"),"Existing verification status invalidates on content change"));
        checks.Add(new("no-automatic-receipt",guarded.Submission is null,"Tool availability never invents a submission"));
        await SaveAsync(dir,"checks.json",checks,ct);Console.WriteLine($"FINAL REQUEST CHECK: {checks.Count(c=>c.Passed)}/{checks.Count}; no provider calls");return checks.All(c=>c.Passed)?0:2;
    }
    private sealed class FinalProbe(string name):IAgentTool
    {
        internal int Calls;
        public ToolDescriptor Descriptor{get;}=new(name,name,"1","probe",JsonSerializer.SerializeToElement(new{type="object",properties=new{},additionalProperties=false}));
        public ToolPermission DescribePermission(JsonElement args)=>new(ToolAccess.None,true,[],[],[]);
        public ToolExecutionPlan DescribeExecution(JsonElement args)=>ToolExecutionPlan.Serial;
        public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation,CancellationToken ct){Calls++;return ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new{ok=true})));}
    }
}

internal static partial class HistoricalExperiment
{
    private static async Task FreezeFinalRequestAsync(string root,string corpus,string dir,CancellationToken ct)
    {
        var calibration=FinalRequestCalibrationDirectory??throw new InvalidDataException("Calibration required");var bytes=await File.ReadAllBytesAsync(Path.Combine(calibration,"checks.json"),ct);using var checks=JsonDocument.Parse(bytes);
        if(checks.RootElement.GetArrayLength()!=14||checks.RootElement.EnumerateArray().Any(c=>!c.GetProperty("Passed").GetBoolean()))throw new InvalidDataException("Final request calibration failed");
        await File.WriteAllBytesAsync(Path.Combine(dir,"calibration-checks.json"),bytes,ct);
        await SaveAsync(dir,"final-request-plan.json",new{Schema="final-request-plan.v1",PlanRevision="b",ExcludedPilot="20261209-030505-final-request-5b13b61f",ExpectedTrials=4,Split="development",Repeats=2,Order=new[]{"current","submit-only","submit-only","current"},CalibrationDirectory=calibration,CalibrationHash=ByteHash(bytes),CatalogHash=GateV3CatalogHash,SkillHash=Program.Hash(Skill),FinalRequest=12,OnlyTool="submit_source",CommonVerificationAndGrading="v3-aggregate",AutomaticSubmission=false,RequirePublicPassToSubmit=false,Retries=false,NewCandidate=false},ct);
        File.Copy(Path.Combine(corpus,"drivers","workspace-gates.cs.txt"),Path.Combine(dir,"driver.cs.txt"));File.Copy(Path.Combine(root,"spike","Dougong.Evolution.Experiment","corpus-next","catalog.json"),Path.Combine(dir,"parent-catalog.json"));File.Copy(Path.Combine(root,"spike","Dougong.Evolution.Experiment","corpus","catalog.json"),Path.Combine(dir,"prior-catalog.json"));
        var snapshot=Path.Combine(dir,"runner-snapshot");Directory.CreateDirectory(snapshot);foreach(var f in Directory.GetFiles(AppContext.BaseDirectory).Where(f=>f.EndsWith(".dll",StringComparison.Ordinal)||f.EndsWith(".json",StringComparison.Ordinal)))File.Copy(f,Path.Combine(snapshot,Path.GetFileName(f)));
        var sources=Path.Combine(dir,"experiment-source");Directory.CreateDirectory(sources);var hashes=new Dictionary<string,string>();foreach(var f in Directory.GetFiles(Path.Combine(root,"spike","Dougong.Evolution.Experiment")).Where(f=>f.EndsWith(".cs",StringComparison.Ordinal)||f.EndsWith(".csproj",StringComparison.Ordinal))){File.Copy(f,Path.Combine(sources,Path.GetFileName(f)));hashes.Add(Path.GetFileName(f),ByteHash(await File.ReadAllBytesAsync(f,ct)));}await SaveAsync(sources,"sha256.json",hashes,ct);
    }
}
