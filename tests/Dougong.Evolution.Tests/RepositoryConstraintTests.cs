namespace Dougong.Evolution.Tests;

public sealed class RepositoryConstraintTests
{
    private static RepositoryAssertion[] Claims(string expected) =>
    [
        new("old", "input", expected, ["legacy"]),
        new("peer", "input", "answer", ["spec"]),
        new("other", "input", "answer", ["caller"])
    ];

    [Fact]
    public void CorroborationExcludesTheAssertionUnderReview()
    {
        var claims = Claims("answer");
        Assert.All(RepositoryConstraints.Assess("target", claims, claims.Reverse().ToArray()),
            c => Assert.Equal(HarnessOldExpectation.Supported, c.Expectation));
        claims = Claims("different");
        var result = RepositoryConstraints.Assess("target", claims, claims);
        Assert.Equal("old", Assert.Single(result, r => r.Expectation == HarnessOldExpectation.Disputed).Test);
        Assert.Equal(2, result.Count(r => r.Expectation == HarnessOldExpectation.Unknown));
    }

    [Theory]
    [InlineData("caller")]
    [InlineData("LEGACY")]
    [InlineData("Target")]
    public void SharedOrCircularOriginsDoNotVote(string shared)
    {
        var claims = Claims("answer");
        claims[1] = claims[1] with { Origins = ["spec", shared] };
        var result = RepositoryConstraints.Assess("target", claims, claims);
        Assert.Equal(HarnessOldExpectation.Unknown, result.Single(r => r.Test == "old").Expectation);
    }

    [Fact]
    public void InputSwapsAndUnstableRunsAbstain()
    {
        var claims = Claims("answer");
        var changed = Claims("answer");
        changed[1] = changed[1] with { Input = "different" };
        Assert.All(RepositoryConstraints.Assess("target", claims, changed),
            c => Assert.Equal(HarnessOldExpectation.Unknown, c.Expectation));
        Assert.All(RepositoryConstraints.Assess("target", changed, changed),
            c => Assert.Equal(HarnessOldExpectation.Unknown, c.Expectation));
        Assert.Throws<InvalidDataException>(() => RepositoryConstraints.Assess("target", [..claims, claims[0]], claims));
    }

    private sealed class Host(string fault) : IRepositorySandbox
    {
        public int Requests;
        public Task<RepositoryAttempt> GenerateAsync(HarnessEvaluationRequest request, CancellationToken ct)
        {
            Requests++;
            return Task.FromResult(new RepositoryAttempt("patch", new(7, null, "USD")));
        }

        public Task<RepositoryTestReplay> ReplayAsync(HarnessEvaluationTask task, string? change, CancellationToken ct)
        {
            var claims = Claims(fault == "conflict" || change != null && fault == "swap" ? "wrong" : "answer");
            claims[0] = claims[0] with { Failure = fault == "wrong-site" ? "different" : "assert" };
            var events = claims.Select(a => a.Test == "old" && change == null
                ? new RepositoryEvent(a.Test,"failed","assert",true,false)
                : new RepositoryEvent(a.Test,"passed","",true,false)).ToArray();
            return Task.FromResult(new RepositoryTestReplay("base","tests","target",change ?? "",events)
                { Assertions = claims });
        }
    }

    [Theory]
    [InlineData("supported",1,true)]
    [InlineData("conflict",0,false)]
    [InlineData("wrong-site",0,false)]
    [InlineData("swap",1,false)]
    public async Task OldFailureRequiresFrozenSupport(string fault, int calls, bool approved)
    {
        var host = new Host(fault);
        var result = await new RepositoryEvidenceEvaluator(host).EvaluateAsync(new("r","t",new("task","issue"),
            new("bundle","hash",1),new("bundle",[])),default);
        Assert.Equal(calls,host.Requests);
        Assert.Equal(approved,result.Passed);
        Assert.Equal(7L*calls,result.Metrics!.Usage.Tokens);
    }
}
