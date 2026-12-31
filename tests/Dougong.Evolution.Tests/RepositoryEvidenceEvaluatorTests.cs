namespace Dougong.Evolution.Tests;

public sealed class RepositoryEvidenceEvaluatorTests
{
    private sealed class Runner(string fault) : IRepositorySandbox
    {
        public List<string?> Calls { get; } = [];
        public int Generated;
        public Task<RepositoryAttempt> GenerateAsync(HarnessEvaluationRequest request,CancellationToken ct)
        {
            Generated++;
            return Task.FromResult(new RepositoryAttempt(fault=="invalid" ? null : "patch",new(15,null,"USD")));
        }
        public Task<RepositoryTestReplay> ReplayAsync(HarnessEvaluationTask task,string? change,CancellationToken ct)
        {
            Calls.Add(change);
            bool candidate=change!=null;
            bool green=candidate && fault!="unchanged" || fault=="all-green";
            if (fault=="rollback" && Calls.Count==5 || fault=="flaky" && Calls.Count==2 ||
                fault=="unstable" && Calls.Count==4) green=!green;
            var failure=new RepositoryEvent("test",green?"passed":"failed",green?"":"assert",
                !(candidate && fault=="bypass"),fault!="old");
            var guard=new RepositoryEvent("old","passed","",fault!="no-coverage",false);
            if(candidate && fault=="lost") guard=guard with { Outcome="skipped" };
            if(candidate && fault=="duplicate") guard=failure;
            if (fault.StartsWith("derived", StringComparison.Ordinal))
            {
                failure = failure with { Changed = false, Relation = candidate && fault == "derived-swap" ? "other" : "roundtrip" };
                var first = guard with { Id = "first", Relation = "roundtrip" };
                var second = first with { Id = "second", Relation = fault == "derived-mixed" ? "other" : "roundtrip" };
                if (candidate && fault == "derived-lost") first = first with { Covered = false };
                return Task.FromResult(new RepositoryTestReplay("commit", "tree", "method", change ?? "",
                    fault == "derived-only" ? [first, second, failure] : [guard, first, second, failure]));
            }
            return Task.FromResult(new RepositoryTestReplay("commit",candidate && fault=="tests"?"modified":"tree",
                "method",change??"",candidate && fault=="missing"?[failure]:[guard,failure]));
        }
    }

    private static Task<HarnessTaskEvaluation> Evaluate(Runner runner) =>
        new RepositoryEvidenceEvaluator(runner).EvaluateAsync(new("run","trial",new("job","prompt"),
            new("bundle","hash",1),new("bundle",[])),default);

    [Fact]
    public async Task RedGreenRevertWithUnchangedGuards()
    {
        var runner=new Runner("");
        var result=await Evaluate(runner);
        Assert.True(result.Passed);
        Assert.Equal(new string?[]{null,null,"patch","patch",null},runner.Calls);
        Assert.Null(result.BehaviorProbes);
        Assert.Equal(15,result.Metrics!.Usage.Tokens);
    }

    [Theory]
    [InlineData("derived-mixed")]
    [InlineData("derived-only")]
    [InlineData("all-green")]
    [InlineData("no-coverage")]
    [InlineData("old")]
    [InlineData("flaky")]
    public async Task AbsentEvidenceSpendsNothing(string fault)
    {
        var runner=new Runner(fault);
        var result=await Evaluate(runner);
        Assert.False(result.Completed);
        Assert.Equal(0,runner.Generated);
    }

    [Theory]
    [InlineData("derived-lost")]
    [InlineData("derived-swap")]
    [InlineData("rollback")]
    [InlineData("unstable")]
    [InlineData("lost")]
    [InlineData("bypass")]
    [InlineData("tests")]
    [InlineData("missing")]
    [InlineData("unchanged")]
    [InlineData("invalid")]
    public async Task NoCreditForMissingOrChangedEvidence(string fault)
    {
        var result=await Evaluate(new Runner(fault));
        Assert.False(result.Passed);
        Assert.Equal(15,result.Metrics!.Usage.Tokens);
    }

    [Fact]
    public async Task DerivedFailureRequiresPassingSiblingsAndOriginalGuards()
    {
        var result = await Evaluate(new Runner("derived"));
        Assert.True(result.Passed);
        Assert.Null(result.BehaviorProbes);
        Assert.Equal(1, result.ExecutionEvidence!.Value.GetProperty("derived").GetInt32());
    }

    [Fact]
    public async Task DuplicateTestIdentityFailsClosed() =>
        await Assert.ThrowsAsync<InvalidDataException>(()=>Evaluate(new Runner("duplicate")));
}
