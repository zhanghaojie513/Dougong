using System.Runtime.CompilerServices;
using System.Text.Json;
using Dougong.Agent;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Tests;

public sealed class AutoHarnessTests : IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
    public void Dispose(){if (Directory.Exists(root)) Directory.Delete(root,true);}
    private sealed class Client(string decision="{}",params string[] calls) : IChatClient
    {
        public int Count;
        public string LastToolText = "";
        public List<string[]> Names { get; }=[];
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options=null,CancellationToken cancellationToken=default)
        {
            Assert.DoesNotContain("private-validation",messages.Last().Text);
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,decision)){Usage=new UsageDetails{TotalTokenCount=15}});
        }
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options=null,[EnumeratorCancellation] CancellationToken cancellationToken=default)
        {
            await Task.CompletedTask;
            LastToolText = messages.LastOrDefault(m=>m.Role==ChatRole.Tool)?.Text ?? "";
            Names.Add(options.ReadToolDeclarations().Select(t=>t.Id).ToArray());
            if(Count<calls.Length) yield return new(ChatRole.Assistant,[new FunctionCallContent("id"+Count,calls[Count++],new Dictionary<string,object?>())]);
            else yield return new(ChatRole.Assistant,"ack");
        }
        public void Dispose(){}
        public object? GetService(Type type,object? key=null)=>null;
    }
    private sealed class Tool(string id):IAgentTool
    {
        public int Runs;
        public ToolDescriptor Descriptor{get;}=new(id,id,"1","local",JsonSerializer.SerializeToElement(new{type="object",properties=new{},additionalProperties=false}));
        public ToolPermission DescribePermission(JsonElement args)=>new(ToolAccess.None,true,[],[],[]);
        public ToolExecutionPlan DescribeExecution(JsonElement args)=>ToolExecutionPlan.Serial;
        public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation i,CancellationToken ct)
        {Runs++;return ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new{ok=true})));}
    }
    private sealed class Approve : IToolApprover
    {
        public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest r,CancellationToken ct=default)=>ValueTask.FromResult(ToolApprovalDecision.Allow());
    }
    private async Task<PinnedHarnessSession> Pin(HarnessWorkflowPolicy policy)
    {
        var store=new HarnessBundleStore(root);
        var b=HarnessBundleTests.Bundle("test",tools:["read","export"]);
        var v=await store.ImportAsync(b with {Assets=[..b.Assets,new(HarnessAssetKind.Workflow,"flow",JsonSerializer.Serialize(policy))]});
        await store.ActivateAsync(v,0,"test");
        return await store.BindSessionAsync("test",b.Name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Workflow_requires_host_authorization_and_keeps_native_transcript(bool authorize)
    {
        var session=await Pin(new("read","export",true));
        using var client=new Client("{}","read","export");
        var result=await session.RunWorkflowAsync(new("test","turn",[],"query"),client,[new Tool("read"),new Tool("export")],new Approve(),_=>authorize);
        Assert.Equal("ack",result.NativeText);
        Assert.Equal(authorize?"{\"ok\":true}":"ack",result.Output);
        Assert.Equal(["read"],client.Names[0]);
        Assert.Equal(["export"],client.Names[1]);
        Assert.Empty(client.Names[2]);
        Assert.Equal(authorize,client.LastToolText.Contains("Host captured",StringComparison.Ordinal));
        Assert.Throws<InvalidOperationException>(()=>session.CreateRuntime(client,[],new Approve()));
    }

    [Fact]
    public async Task Hidden_tool_cannot_be_dispatched()
    {
        var session=await Pin(new("read"));
        using var client=new Client("{}","export");
        var export=new Tool("export");
        await session.RunWorkflowAsync(new("test","turn",[],"query"),client,[new Tool("read"),export],new Approve());
        Assert.Equal(0,export.Runs);
    }
    [Fact]
    public async Task Workflow_rejects_unavailable_tool()
        =>await Assert.ThrowsAsync<InvalidDataException>(()=>Pin(new("unknown")));

    [Fact]
    public async Task Repeated_result_never_selects_an_arbitrary_payload()
    {
        var session=await Pin(new(ResultTool:"export"));
        using var client=new Client("{}","export","export");
        var result=await session.RunWorkflowAsync(new("test","turn",[],"query"),client,[new Tool("export")],new Approve(),_=>true);
        Assert.Null(result.Trace.ProjectedTool);
        Assert.Equal("ack",result.Output);
    }

    [Fact]
    public async Task Tool_restrictions_apply_at_dispatch_even_when_the_model_repeats_a_hidden_call()
    {
        var session=await Pin(new(SuppressSuccessfulRepeats:true));
        using var client=new Client("{}","read","read");
        var tool=new Tool("read");
        await session.RunWorkflowAsync(new("test","turn",[],"query"),client,[tool],new Approve());
        Assert.Equal(1,tool.Runs);
    }

    [Theory]
    [InlineData("{\"workflow\":{\"resultTool\":\"read\"}}","unapproved-export")]
    [InlineData("{\"keepTools\":[\"other\"]}","tool-expansion")]
    [InlineData("{\"workflow\":{\"firstTool\":\"other\"}}","invalid-policy")]
    [InlineData("{\"outputLimit\":5}","invalid-policy")]
    public async Task Planner_measures_rejected_model_interventions(string field,string reason)
    {
        using var client=new Client("{\"diagnosis\":\"test\",\"hypothesis\":\"test\",\"evidenceIds\":[\"id\"],"+field[1..]);
        var planner=new AutonomousHarnessPlanner(client,u=>new(u.TotalTokenCount,0,"USD"),"USD",[]);
        var proposal=await planner.ProposeAsync(new(HarnessBundleTests.Bundle("test",tools:["read"]),
            [new("task","request","bad",[new("check",false,"id")],"id",false,null)]),default);
        Assert.Equal(reason,proposal.RejectionRule);
        Assert.Equal(15,proposal.Usage.Tokens);
    }

    [Fact]
    public async Task Planner_revises_only_the_body_of_an_enabled_skill()
    {
        using var client=new Client("""{"diagnosis":"format","hypothesis":"clarify","evidenceIds":["id"],"skillTarget":"writer","skillBody":"Return plain text."}""");
        var planner=new AutonomousHarnessPlanner(client,u=>new(u.TotalTokenCount,0,"USD"),"USD",[]);
        var bundle=HarnessBundleTests.Bundle("test",tools:["skill"]);
        const string header="---\nname: writer\ndescription: Format text.\n---\n";
        var assets=bundle.Assets.Append(new(HarnessAssetKind.Skill,"writer",header+"Return Markdown.")).ToArray();
        var proposal=await planner.ProposeAsync(new(bundle with{Assets=assets},
            [new("task","request","bad",[new("check",false,"id")],"id",false,null)]),default);
        Assert.Null(proposal.RejectionRule);
        Assert.Equal(header+"Return plain text.",proposal.Bundle.Assets.Single(a=>a.Kind==HarnessAssetKind.Skill).Content);
    }

    private sealed class OpenEval(bool codeImproves, bool swap = false):IHarnessBundleEvaluator
    {
        public Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest r,CancellationToken ct)
        {
            var pass=r.Task.Id.StartsWith('v') || r.Bundle.Assets.Any(a=>a.Target=="auto-guidance");
            var row = new HarnessTaskEvaluation(true,pass,
                [new("task",pass,r.Task.Id),new("behavior",pass || !codeImproves,r.Task.Id)],
                new(pass?1:0,1,new(20,0,"USD")),"host",r.Task.Id)
                { ExecutionEvidence=JsonSerializer.SerializeToElement(new { openVerifier=true }) };
            if (!swap) return Task.FromResult(row);
            var json = JsonSerializer.SerializeToNode(row)!;
            json["ProbePasses"] = pass ? "011" : "100";
            return Task.FromResult(json.Deserialize<HarnessTaskEvaluation>()!);
        }
    }

    [Theory]
    [InlineData(true,HarnessEvolutionOutcome.NoImprovement,true)]
    [InlineData(false,HarnessEvolutionOutcome.NoImprovement,false)]
    [InlineData(true,HarnessEvolutionOutcome.ValidatedCandidate,false)]
    public async Task OpenCodeRequiresMoreThanBetterReceipts(bool codeImproves,HarnessEvolutionOutcome expected,bool swap)
    {
        var store=new HarnessBundleStore(root);
        await store.ActivateAsync(await store.ImportAsync(HarnessBundleTests.Bundle("test")),0,"test");
        using var client=new Client(JsonSerializer.Serialize(new{diagnosis="format",hypothesis="clarify",evidenceIds=new[]{"d1"},systemInstruction="Return JSON"}));
        var result=await new AutoHarness(store,client,new OpenEval(codeImproves,swap),u=>new(u.TotalTokenCount,0,"USD"),root)
            .OptimizeAsync(new("application","holdout","test",[new("d1","one"),new("d2","two")],
                [new("v1","private-validation"),new("v2","private-validation")]){Repeats=1,MaximumRounds=1});
        Assert.Equal(expected,result.Evaluation.Outcome);
        Assert.Equal(codeImproves && !swap ? 8 : 4,result.Evaluation.TaskExecutions);
    }

    private sealed class Eval(bool reject):IHarnessBundleEvaluator
    {
        public Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest r,CancellationToken ct)
        {
            var changed=r.Bundle.Assets.Any(a=>a.Target=="auto-guidance");
            var pass=r.Task.Id.StartsWith('v') ? !changed || !reject : changed;
            return Task.FromResult(new HarnessTaskEvaluation(true,pass,[new("task",pass,r.Task.Id)],new(pass?1:0,1,new(20,0,"USD")),"host",r.Task.Id));
        }
    }
    [Theory]
    [InlineData("d1",false,HarnessEvolutionOutcome.ValidatedCandidate)]
    [InlineData("d1",true,HarnessEvolutionOutcome.ValidationRejected)]
    [InlineData("v1",false,HarnessEvolutionOutcome.NoImprovement)]
    public async Task No_holdout_leak_and_no_delivery_before_validation(string citation,bool reject,HarnessEvolutionOutcome outcome)
    {
        var store=new HarnessBundleStore(root);
        var v=await store.ImportAsync(HarnessBundleTests.Bundle("test"));
        await store.ActivateAsync(v,0,"test");
        using var client=new Client(JsonSerializer.Serialize(new{diagnosis="format",hypothesis="clarify",evidenceIds=new[]{citation},systemInstruction="Return JSON"}));
        var result=await new AutoHarness(store,client,new Eval(reject),u=>new(u.TotalTokenCount,0,"USD"),root)
            .OptimizeAsync(new("application","holdout","test",[new("d1","one"),new("d2","two")],
              [new("v1","private-validation"),new("v2","private-validation")]){Repeats=1,MaximumRounds=1});
        Assert.Equal(outcome,result.Evaluation.Outcome);
        Assert.Equal(15+20*result.Evaluation.TaskExecutions,result.Evaluation.KnownTokens);
        var success=outcome==HarnessEvolutionOutcome.ValidatedCandidate;
        Assert.Equal(success,File.Exists(result.Package));
        Assert.Equal(success?2:1,(await store.GetActiveAsync("application"))!.Revision);
        Assert.Equal(2,Assert.Single(Assert.Single(result.Planning).Findings).TaskIds.Count);
    }

    [Fact]
    public async Task SupervisorSurvivesRestartAndRollsBackOnlyItsOwnActivation()
    {
        var store=new HarnessBundleStore(root);
        var initial=await store.ImportAsync(HarnessBundleTests.Bundle("test"));
        await store.ActivateAsync(initial,0,"original");
        using var client=new Client(JsonSerializer.Serialize(new {diagnosis="format",hypothesis="guide",
            evidenceIds=new[]{"d1"},systemInstruction="Return JSON"}));
        var plan=new HarnessEvolutionPlan("application","set","host",
            [new("d1","one"),new("d2","two")],[new("v1","a"),new("v2","b")])
            { Repeats=1,MaximumRounds=1,ValidationEvidenceIds=["first","second"] };
        ContinuousAutoHarness Start() => new(store,new AutoHarness(store,client,new Eval(false),
            u=>new(u.TotalTokenCount,0,"USD"),root),"application",(_,_)=>Task.FromResult<HarnessEvolutionPlan?>(plan),2,2);
        var previous=await store.BindSessionAsync("previous","application");
        var worker=Start();
        Assert.True(await worker.RecordAsync(new("1",previous.Binding,false,"a")));
        Assert.False(await worker.RecordAsync(new("1",previous.Binding,false,"b")));
        Assert.Equal("Monitoring",(await worker.AdvanceAsync()).Stage);
        Assert.True(await worker.RecordAsync(new("2",previous.Binding,false,"b")));
        var promotion = await Start().AdvanceAsync();
        Assert.Equal("Promoted",promotion.Stage);
        Assert.Equal("Monitoring",(await Start().TrackValidatedActivationAsync(promotion.RunId!)).Stage);
        var live=await store.BindSessionAsync("new","application");
        Assert.False(await worker.RecordAsync(new("3",previous.Binding,false,"c")));
        await worker.RecordAsync(new("4",live.Binding,false,"d"));
        await worker.RecordAsync(new("5",live.Binding,false,"e"));
        Assert.Equal("RolledBack",(await Start().AdvanceAsync()).Stage);
        Assert.Equal(initial,(await store.GetActiveAsync("application"))!.Version);
        Assert.Equal(live.Binding,(await store.BindSessionAsync("new","application")).Binding);
        Assert.Equal("Monitoring",(await Start().AdvanceAsync()).Stage);
    }
}
