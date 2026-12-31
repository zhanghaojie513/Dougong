namespace Dougong.Evolution.Tests;

public sealed class RepositoryObservedRelationsTests
{
    private const string Subject = "entry.py:render";
    private const string Child = "cells.py:format_value";
    private const string Reference = "examples.py:expected_value";

    private sealed class Runner(string scenario) : IRepositoryInterventionSandbox, IRepositoryFileReplay
    {
        public int Generated { get; private set; }
        public int Omissions { get; private set; }

        public Task<RepositoryAttempt> GenerateAsync(HarnessEvaluationRequest request, CancellationToken ct)
        {
            Generated++;
            return Task.FromResult(new RepositoryAttempt("candidate", new(80, null, "USD"))
            {
                EditedMethods = scenario == "reference-edit" ? [Subject, Reference] : [Subject, Child]
            });
        }

        private RepositoryTestReplay Replay(string? change, string? omitted = null)
        {
            bool candidate = change == "candidate" && omitted == null;
            bool suppression = change == "suppress:" + Subject;
            var rows = Enumerable.Range(0, 4).Select(i =>
            {
                bool matches = i < 2 || candidate && (i == 2 || scenario != "partial");
                matches |= scenario == "disconnected" && (omitted == "entry.py" && i == 2 ||
                    omitted == "cells.py" && i == 3);
                var expected = (candidate && scenario == "moving-reference" ? "changed:" : "expected:") + i;
                var actual = matches ? expected : "baseline:" + i;
                if (suppression && (i < 2 || scenario != "insensitive"))
                    actual = "suppressed:" + i;
                if (omitted != null && i == 3 && scenario == "different-mismatch")
                    actual = "different:" + i;
                return new RepositoryRelationObservation("case:" + i, "existing-test", "input:" + i,
                    scenario == "reused-data" ? "one-fixture" : "fixture:" + i,
                    Subject, Reference, actual, expected,
                    scenario == "shared-implementation" ? [Subject, Child, Reference] : [Subject, Child],
                    [Reference]);
            }).ToArray();
            var events = rows.Select(r => new RepositoryEvent(r.Test, r.Actual == r.Expected ? "passed" : "failed",
                r.Actual == r.Expected ? "" : "repository-relation-mismatch", true, false)
                { Relation = "existing-equality" }).ToList();
            events.Add(new("existing-test", "passed", "", true, false));
            events.Add(new("unrelated", "failed", "other.py:21", true, false));
            var calls = rows.SelectMany(r => new RepositoryInvocation[]
            {
                new(r.Test, Subject), new(r.Test, Child), new(r.Test, Reference), new(r.Test, Child, Subject)
            }).ToList();
            calls.Add(new("existing-test", Subject));
            calls.Add(new("existing-test", Reference));
            calls.Add(new("unrelated", scenario == "unresolved-neighbor" ? "entry.py:other" : "other.py:unrelated"));
            return new("base", "tree", Subject, omitted == null ? change ?? "" : $"omit:{omitted}:{change}", [.. events])
            {
                Calls = [.. calls],
                Relations = rows,
                EditedMethods = (candidate, suppression, omitted) switch
                {
                    (true, _, _) => [Child, Subject],
                    (_, true, _) => [Subject],
                    (_, _, "entry.py") => [Child],
                    (_, _, "cells.py") => [Subject],
                    _ => []
                }
            };
        }

        public Task<RepositoryTestReplay> ReplayAsync(HarnessEvaluationTask task, string? change, CancellationToken ct) =>
            Task.FromResult(Replay(change));

        public Task<RepositoryTestReplay?> SuppressAsync(HarnessEvaluationTask task, string method, CancellationToken ct) =>
            Task.FromResult(method == Subject ? Replay("suppress:" + method) : null);

        public Task<RepositoryTestReplay?> WithoutFileAsync(HarnessEvaluationTask task, string change, string path, CancellationToken ct)
        {
            Omissions++;
            return Task.FromResult<RepositoryTestReplay?>(Replay(change, path));
        }
    }

    [Theory]
    [InlineData("", "reproduced-repair", 1, 4)]
    [InlineData("partial", "unresolved", 1, 0)]
    [InlineData("moving-reference", "unstable-or-changed-contract", 1, 0)]
    [InlineData("reference-edit", "modified-reference", 1, 0)]
    [InlineData("reused-data", "insufficient-independent-coverage", 0, 0)]
    [InlineData("shared-implementation", "insufficient-independent-coverage", 0, 0)]
    [InlineData("insensitive", "insufficient-independent-coverage", 0, 0)]
    [InlineData("unresolved-neighbor", "insufficient-independent-coverage", 0, 0)]
    [InlineData("different-mismatch", "unverified-coordination", 1, 2)]
    [InlineData("disconnected", "unverified-coordination", 1, 4)]
    public async Task IndependentReferenceControlsFullRepairAndFileOmission(string scenario, string feedback,
        int generations, int omissions)
    {
        var host = new Runner(scenario);
        var result = await new RepositoryEvidenceEvaluator(host).EvaluateAsync(
            new("run", "trial", new("job", "prompt"), new("bundle", "hash", 1), new("bundle", [])), default);
        Assert.Equal(feedback, result.Feedback);
        Assert.Equal(feedback == "reproduced-repair", result.Passed);
        Assert.Equal(generations, host.Generated);
        Assert.Equal(omissions, host.Omissions);
    }
}
