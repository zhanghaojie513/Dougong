using Microsoft.Extensions.AI;
using System.Text.Json;

namespace Dougong.Evolution.Tests;

public sealed class RepositoryPolicyTests
{
    private sealed class Planner(string output) : IChatClient
    {
        public int Calls {get;private set;}
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,ChatOptions? options=null,
            CancellationToken cancellationToken=default)
        {
            Calls++;
            Assert.True(options!.Tools is null or {Count:0});
            Assert.Contains("observations",messages.Last().Text);
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,output))
                {Usage=new UsageDetails{TotalTokenCount=13},FinishReason=ChatFinishReason.Stop});
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options=null,CancellationToken cancellationToken=default)=>throw new NotSupportedException();
        public object? GetService(Type serviceType,object? serviceKey=null)=>null;
        public void Dispose(){}
    }

    private static HarnessResourceUsage Meter(UsageDetails u)=>new(u.TotalTokenCount,null,"PLAN");
    private static RepositoryObservation Trial(char commit='a')=>new(Guid.NewGuid().ToString("N"),
        new string(commit,40),"repair example","replace",true,"passed",null);

    [Fact]
    public async Task RevisionRequiresFailureOfThatParentAndKeepsLineage()
    {
        using var initial=new Planner("First advice");
        var (parent,cost)=await RepositoryPolicy.InduceAsync(initial,Meter,[Trial()]);
        Assert.Equal(13,cost.Tokens);
        using var revise=new Planner("Revised\n    advice");
        var control=Trial('b') with {Passed=false,Outcome="rejected"};
        await Assert.ThrowsAsync<InvalidDataException>(()=>RepositoryPolicy.InduceAsync(revise,Meter,[control],parent));
        await Assert.ThrowsAsync<InvalidDataException>(()=>RepositoryPolicy.InduceAsync(revise,Meter,
            [control with {Policy=new string('C',64)}],parent));
        Assert.Equal(0,revise.Calls);
        var (next,_)=await RepositoryPolicy.InduceAsync(revise,Meter,[control with {Policy=parent.Digest()}],parent);
        Assert.Equal(parent.Digest(),next.Parent);
        Assert.Equal("Revised advice",next.Advice);
        Assert.Equal([new string('a',40),new string('b',40)],next.Commits);
        Assert.NotEqual(parent.EvidenceHash,next.EvidenceHash);
        Assert.Equal(next.Digest(),JsonSerializer.Deserialize<RepositoryPolicy>(JsonSerializer.Serialize(next))!.Digest());
    }

    [Fact]
    public async Task RejectsDuplicateTrialsFailuresOnlyAndUnmeteredCandidates()
    {
        using var model=new Planner("Text");
        var trial=Trial();
        await Assert.ThrowsAsync<InvalidDataException>(()=>RepositoryPolicy.InduceAsync(model,Meter,[trial,trial]));
        await Assert.ThrowsAsync<InvalidDataException>(()=>RepositoryPolicy.InduceAsync(model,Meter,[trial with {Passed=false}]));
        Assert.Equal(0,model.Calls);
        await Assert.ThrowsAsync<InvalidDataException>(()=>RepositoryPolicy.InduceAsync(model,_=>new(null,null,"PLAN"),[trial]));
    }

    [Fact]
    public void AdviceCannotAddAnEditTargetOrChangeBudgets()
    {
        var policy=new RepositoryPolicy("One | line", [Trial().Commit],new string('B',64),null);
        RepositoryUpstream View(RepositoryPolicy? p)=>new([new("sample.py",1,"render")],
            new Dictionary<string,string>{{"sample.py","def render(text):\n    return text.strip()\n"}},
            "Render the supplied text.",[],true,null,[],policy:p);
        var cold=View(null);
        var adapted=View(policy);
        Assert.Equal(cold.Prompt+policy.Render(),adapted.Prompt);
        Assert.Null(adapted.Suggestion);
        Assert.Equal(cold.Statements.Schema.GetRawText(),adapted.Statements.Schema.GetRawText());
        Assert.Equal(cold.Budget,adapted.Budget);
        Assert.Throws<InvalidDataException>(()=>(policy with {Advice="\nABCD1234| def other():"}).Validate());
    }

    [Fact]
    public void TrainingRevisionCannotReappearInEvaluation()
    {
        var trial=Trial();
        var policy=new RepositoryPolicy("Advice",[trial.Commit],new string('A',64),null);
        var plan=new SdkPatchValidationPlan(Path.GetTempPath(),trial.Commit,[],
            [new("behavior",Path.GetFullPath("check"),[],10)]);
        var task=new RepositoryRepairTask("task","Example",new(),plan){SymptomOnly=true,Upstream=true};
        RepositoryRepair Load(RepositoryRepairTask t)
        {
            var bytes=JsonSerializer.SerializeToUtf8Bytes(new RepositoryRepairBatch([t],[]){Policy=policy});
            return new(bytes,HarnessFiles.Hash(bytes));
        }
        Assert.Throws<InvalidDataException>(()=>Load(task));
        var other=task with {Plan=plan with {BaseCommit=new string('b',40)}};
        _=Load(other);
        Assert.Throws<InvalidDataException>(()=>Load(other with {ConventionScope="private"}));
    }
}
