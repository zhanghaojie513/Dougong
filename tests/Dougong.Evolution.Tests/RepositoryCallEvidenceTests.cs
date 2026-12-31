namespace Dougong.Evolution.Tests;

public sealed class RepositoryCallEvidenceTests
{
    private const string Caller = "a.py:g";
    private const string Method = "b.py:f";

    private sealed class Runner(string fault) : IRepositoryInterventionSandbox, IRepositoryFileReplay
    {
        public int Generated, Controls, Originals, Omissions;
        private string[] Manifest => fault switch
        {
            "missing" => [],
            "unknown" => [Method, "unknown.py:h"],
            "extra" => [Method, "c.py:h"],
            "unrelated" => ["c.py:h"],
            _ => [Caller, Method]
        };

        public Task<RepositoryAttempt> GenerateAsync(HarnessEvaluationRequest request, CancellationToken ct)
        {
            Generated++;
            return Task.FromResult(new RepositoryAttempt("patch", new(12, null, "USD")) { EditedMethods = Manifest });
        }

        private RepositoryTestReplay Make(string? change)
        {
            var guard = new RepositoryEvent("guard", "passed", "", true, false);
            var issue = new RepositoryEvent("issue", "failed", "AssertionError", true, false) { Reactivated = fault != "ordinary" };
            var edge = new RepositoryInvocation("guard", Method, Caller);
            var trigger = new RepositoryInvocation("issue", Method, fault == "mismatch" ? "d.py:j" : Caller);
            RepositoryInvocation[] calls = [edge, trigger, new("guard", Method), new("issue", Method), new("guard", "c.py:h")];
            string[] edits = [];
            if (change == "patch")
            {
                issue = issue with { Outcome = "passed", Failure = "" };
                edits = fault == "partial" ? [Method] : Manifest;
                if (fault == "lost") calls = calls[1..];
            }
            else if (change != null)
            {
                edits = [Method];
                guard = guard with { Outcome = "failed", Failure = fault == "crash" ? "TypeError" : "AssertionError" };
                if (fault == "flaky" && Controls == 2) calls = calls[1..];
            }
            else if (++Originals == 3 && fault == "dirty") calls = calls[1..];
            var sibling = issue with { Id = "other" };
            if (fault == "partial-fix" && change == "patch")
                sibling = sibling with { Outcome = "failed", Failure = "AssertionError" };
            calls = [.. calls, trigger with { Test = "other" }];
            RepositoryAssertion first = new("issue", "input1", "x", ["fixture"]) { Failure = "AssertionError", Method = fault == "wrong-site" ? Caller : Method };
            RepositoryAssertion other = new("other", fault == "duplicate" ? "input1" : "input2", "y",
                [fault == "shared" ? "FIXTURE" : "example"])
            { Failure = "AssertionError", Method = Method };
            return new("base", "tests", "graph", change ?? "", [guard, issue, sibling])
            {
                Calls = calls,
                EditedMethods = edits,
                Assertions = fault == "absent" ? [] : [first, other]
            };
        }

        public Task<RepositoryTestReplay?> WithoutFileAsync(HarnessEvaluationTask task, string change, string path, CancellationToken ct)
        {
            Omissions++;
            var partial = Make("omit:" + path + ":" + change);
            var events = partial.Events;
            events[0] = events[0] with { Outcome = "passed", Failure = "" };
            if (fault == "redundant" && path == "b.py")
                events = events.Select(e => e with { Outcome = "passed", Failure = "" }).ToArray();
            if (fault == "crashing-omission") events[1] = events[1] with { Failure = "TypeError" };
            return Task.FromResult<RepositoryTestReplay?>(partial with
            {
                Events = events,
                EditedMethods = [path == "a.py" ? Method : Caller],
                TestTree = fault == "changed-omission" ? "drift" : "tests"
            });
        }

        public Task<RepositoryTestReplay> ReplayAsync(HarnessEvaluationTask task, string? change, CancellationToken ct)
            => Task.FromResult(Make(change));

        public Task<RepositoryTestReplay?> SuppressAsync(HarnessEvaluationTask task, string method, CancellationToken ct)
        {
            Assert.Equal(Method, method);
            Controls++;
            return Task.FromResult<RepositoryTestReplay?>(Make("suppress:" + method));
        }
    }

    private static Task<HarnessTaskEvaluation> Run(Runner host) =>
        new RepositoryEvidenceEvaluator(host).EvaluateAsync(new("run", "trial", new("job", "prompt"),
            new("bundle", "hash", 1), new("bundle", [])), default);

    [Fact]
    public async Task AtomicCallerAndCalleeEditRequiresReversibleIntervention()
    {
        var host = new Runner("");
        var result = await Run(host);
        Assert.True(result.Passed);
        Assert.Equal(2, host.Controls);
        Assert.Equal(5, host.Originals);
        Assert.Equal(4, host.Omissions);
        Assert.Equal(1, host.Generated);
    }

    [Fact]
    public async Task OrdinaryOldFailuresAreDiscoveredWithoutChangedFlags()
    {
        var host = new Runner("ordinary");
        Assert.True((await Run(host)).Passed);
        Assert.Equal(4, host.Omissions);
    }

    [Theory]
    [InlineData("crash", 0)]
    [InlineData("dirty", 0)]
    [InlineData("mismatch", 0)]
    [InlineData("missing", 1)]
    [InlineData("partial", 1)]
    [InlineData("unknown", 1)]
    [InlineData("extra", 1)]
    [InlineData("unrelated", 1)]
    [InlineData("lost", 1)]
    [InlineData("absent", 0)]
    [InlineData("wrong-site", 0)]
    [InlineData("duplicate", 0)]
    [InlineData("shared", 0)]
    [InlineData("partial-fix", 1)]
    [InlineData("redundant", 1)]
    [InlineData("crashing-omission", 1)]
    [InlineData("changed-omission", 1)]
    public async Task UnsupportedOrIncompleteReplayCannotEarnCredit(string fault, int generations)
    {
        var host = new Runner(fault);
        Assert.False((await Run(host)).Passed);
        Assert.Equal(generations, host.Generated);
    }

    [Fact]
    public async Task DriftingInterventionCannotReachGenerator()
    {
        var host = new Runner("flaky");
        await Assert.ThrowsAsync<InvalidDataException>(() => Run(host));
        Assert.Equal(0, host.Generated);
    }
}
