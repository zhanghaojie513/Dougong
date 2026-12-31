using System.Text.Json;

namespace Dougong.Evolution.Tests;

public sealed class HarnessLearningRuntimeTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(),"dougong-learning-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(root)) OwnedTestDirectory.Delete(root); }
    private static HarnessBehaviorProbe Evidence(string actual) =>
        new("input",actual,"old",["target"],[new("new",["caller"]),new("new",["other"])]);
    private static HarnessVerdict Evaluate(HarnessBehaviorProbe a, HarnessBehaviorProbe b) =>
        HarnessCorrectness.Compare([a,a],[b,b]);

    [Fact]
    public void DisjointSourcesCanDisputeAnOldExpectationButSharedOriginsCannot()
    {
        var a = Evidence("old");
        Assert.Equal(new HarnessVerdict(HarnessEvidenceState.Repaired,HarnessOldExpectation.Disputed),
            Evaluate(a,Evidence("new")));
        var shared = a with { References = [new("new",["data","one"]),new("new",["DATA","two"])] };
        Assert.Equal(HarnessEvidenceState.Unknown,Evaluate(shared,shared).State);
        var circular = a with { TargetRoots = ["caller"] };
        Assert.Equal(HarnessEvidenceState.Unknown,Evaluate(circular,circular).State);
        var conflict = a with { References = [..a.References,new("opposite",["third"])] };
        Assert.Equal(HarnessEvidenceState.Unknown,Evaluate(conflict,conflict).State);
    }

    [Fact]
    public void FlakyOrSwappedInputsCannotEarnCredit()
    {
        var a = Evidence("old");
        var b = Evidence("new");
        Assert.Equal(HarnessEvidenceState.Unknown,HarnessCorrectness.Compare([a,b],[b,b]).State);
        Assert.Equal(HarnessEvidenceState.Unknown,Evaluate(a,b with {Input="other"}).State);
        Assert.Equal(HarnessEvidenceState.Unknown,HarnessCorrectness.Compare([a],[b]).State);
        Assert.Equal(HarnessEvidenceState.Regressed,Evaluate(b,a).State);
    }

    [Fact]
    public async Task DurableReceiptsRequireNetSavingsInDistinctFamiliesAndEvictRegressions()
    {
        var runtime = new HarnessLearningRuntime(root);
        var row = new HarnessExperience("a","one","edit",HarnessEvidenceState.Repaired,100,40,10);
        await runtime.RecordAsync(row);
        await runtime.RecordAsync(row);
        await runtime.RecordAsync(row with { Id="b",Family="two" });
        Assert.Empty(await runtime.AdviseAsync("ONE"));
        Assert.Equal(100m,Assert.Single(await new HarnessLearningRuntime(root).AdviseAsync("three")).NetTokens);
        await runtime.RecordAsync(row with { Id="c",Family="two",State=HarnessEvidenceState.Unknown });
        Assert.Empty(await runtime.AdviseAsync("three"));
        await runtime.RecordAsync(row with { Id="d",State=HarnessEvidenceState.Regressed });
        Assert.True(Assert.Single(await runtime.AdviseAsync("three")).Retired);
        Assert.Equal("other",await runtime.SelectExperimentAsync("three",["edit","other"]));
        await Assert.ThrowsAsync<InvalidDataException>(() => runtime.RecordAsync(row with { LearningTokens=99 }));
    }

    [Fact]
    public async Task CheapFailuresDoNotWinTheExperiment()
    {
        var runtime = new HarnessLearningRuntime(root);
        await runtime.RecordAsync(new("a","one","empty",HarnessEvidenceState.Unknown,null,1,0,1000));
        await runtime.RecordAsync(new("b","two","valid",HarnessEvidenceState.Preserved,null,80,0,100));
        Assert.Equal("valid",await runtime.SelectExperimentAsync("other",["empty","valid"]));
        await runtime.RecordAsync(new("c","three","empty",HarnessEvidenceState.Preserved,null,60,25,100));
        Assert.Equal("valid",await runtime.SelectExperimentAsync("other",["empty","valid"]));
        Assert.Empty(await runtime.AdviseAsync("other"));
    }

    [Fact]
    public async Task ConcurrentWritersAndMissingUsage()
    {
        var runtime = new HarnessLearningRuntime(root);
        await Task.WhenAll(Enumerable.Range(0,10).Select(i => runtime.RecordAsync(new("id"+i,"family"+i,
            "a",HarnessEvidenceState.Repaired,30,10,i==0 ? null : 1))));
        Assert.Equal(10,(await runtime.ReadAsync()).Length);
        Assert.Empty(await runtime.AdviseAsync("new"));
    }

    [Fact]
    public async Task FailedGenerationCostsCanEliminateAnApparentGain()
    {
        var runtime = new HarnessLearningRuntime(root);
        await runtime.RecordAsync(new("a","one","edit",HarnessEvidenceState.Repaired,100,50,5));
        await runtime.RecordAsync(new("b","two","edit",HarnessEvidenceState.Repaired,100,50,5));
        Assert.Single(await runtime.AdviseAsync("other"));
        await runtime.RecordAsync(new("bad","one","Unassigned",HarnessEvidenceState.Unknown,0,0,45));
        Assert.Empty(await runtime.AdviseAsync("other"));
    }

    [Fact]
    public async Task DefaultLocalAdviceDoesNotInventNewDomains()
    {
        var store=new HarnessBundleStore(root);
        await store.ActivateAsync(await store.ImportAsync(Bundle("baseline")),0,"initial");
        foreach (var domain in new[]{"one","two","three"})
        {
            var plan=Plan(domain) with {TaskDomains=null,DevelopmentTasks=[new("d1","first"+domain),new("d2","second"+domain)]};
            var host=new Host(false,false);
            var result=await new HarnessEvolutionEngine(store,host,host).RunAsync(plan);
            Assert.Equal(HarnessEvolutionOutcome.ValidatedCandidate,result.Outcome);
            if (domain=="three") Assert.Equal(1,Assert.Single(host.Seen!.Experience!).Families);
            else Assert.Null(host.Seen!.Experience);
        }
    }

    private static HarnessBundle Bundle(string prompt) => new("test-learning",[
        new(HarnessAssetKind.SystemPrompt,"main",prompt),
        new(HarnessAssetKind.ContextPolicy,"context",JsonSerializer.Serialize(new HarnessContextPolicy(64000,4096))),
        new(HarnessAssetKind.ToolPolicy,"tools",JsonSerializer.Serialize(new HarnessToolPolicy([]))),
        new(HarnessAssetKind.CompletionCheck,"checks",JsonSerializer.Serialize(new HarnessCompletionPolicy(["behavior"])))
    ]);
    private sealed class Host(bool mismatch, bool privateFailure) : IHarnessBundleEvaluator, IHarnessBundleOptimizer
    {
        public HarnessOptimizationRequest? Seen;
        public Task<HarnessOptimizationProposal> ProposeAsync(HarnessOptimizationRequest request,CancellationToken ct)
        {
            Seen=request;
            return Task.FromResult(new HarnessOptimizationProposal(Bundle("candidate"),"change prompt",["d1"],new(2,0,"USD")));
        }
        public Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest request,CancellationToken ct)
        {
            bool updated=request.Bundle.Assets.Single(a=>a.Kind==HarnessAssetKind.SystemPrompt).Content=="candidate";
            bool reserved=request.Task.Id.StartsWith('v');
            string value=updated && !(reserved ? privateFailure : mismatch) ? "new" : "old";
            return Task.FromResult(new HarnessTaskEvaluation(true,updated,[new("behavior",updated,request.TrialId)],
                new(updated?1:0,1,new(updated?5:10,0,"USD")),"",request.TrialId){BehaviorProbes=[Evidence(value)]});
        }
    }
    private static HarnessEvolutionPlan Plan(string domain) => new("test-learning","set-"+domain,"same-evaluator",
        [new("d1","first"),new("d2","second")],[new("v1","third"+domain),new("v2","fourth"+domain)])
    {
        TaskDomains=new Dictionary<string,string>{{"d1",domain},{"d2",domain},{"v1","held-a"},{"v2","held-b"}},
        ValidationEvidenceIds=["first-"+domain,"second-"+domain],MaximumRounds=1,Promotion=HarnessPromotionMode.CandidateOnly
    };
    [Fact]
    public async Task DefaultPathReusesOnlyDevelopmentObservationsAcrossRuns()
    {
        var store=new HarnessBundleStore(root);
        await store.ActivateAsync(await store.ImportAsync(Bundle("baseline")),0,"initial");
        foreach (var domain in new[]{"one","two","three"})
        {
            var host=new Host(false,domain=="three");
            var result=await new HarnessEvolutionEngine(store,host,host).RunAsync(Plan(domain));
            Assert.Equal(domain=="three"?HarnessEvolutionOutcome.ValidationRejected:HarnessEvolutionOutcome.ValidatedCandidate,result.Outcome);
            if(domain=="three") Assert.Equal(36m,Assert.Single(host.Seen!.Experience!).NetTokens);
            else Assert.Null(host.Seen!.Experience);
            var log=await store.ReadRunJournalAsync(result.RunId);
            Assert.Single(log.GetProperty("learning").EnumerateArray());
            Assert.Equal(2,log.GetProperty("judgments").GetArrayLength());
            Assert.All(log.GetProperty("judgments").EnumerateArray(),j =>
                Assert.Equal("Disputed",j.GetProperty("expectation").GetString()));
            Assert.DoesNotContain("caller",JsonSerializer.Serialize(host.Seen));
        }
    }
    [Fact]
    public async Task ContradictedHostSuccessCannotActivate()
    {
        var store=new HarnessBundleStore(root);
        await store.ActivateAsync(await store.ImportAsync(Bundle("baseline")),0,"initial");
        var host=new Host(true,false);
        var result=await new HarnessEvolutionEngine(store,host,host).RunAsync(Plan("one") with {Promotion=HarnessPromotionMode.Automatic});
        Assert.Equal(HarnessEvolutionOutcome.NoImprovement,result.Outcome);
        Assert.Equal(1,(await store.GetActiveAsync("test-learning"))!.Revision);
        var again=await new HarnessEvolutionEngine(store,host,host).RunAsync(Plan("one"));
        Assert.Equal(HarnessEvolutionOutcome.NoImprovement,again.Outcome);
        Assert.Equal(4,again.TaskExecutions);
        var log=await store.ReadRunJournalAsync(again.RunId);
        Assert.Contains("retired-development-regression",log.GetRawText());
    }
}
