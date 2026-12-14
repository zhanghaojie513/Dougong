using Dougong.Evolution;

namespace Dougong.Evolution.Tests;

public sealed class SkillEvolutionEngineTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "evolution-auto-test-" + Guid.NewGuid().ToString("N"));
    private const string Header = "---\nname: repair\ndescription: Repair contracts.\ncustom: keep\n---\n";
    private const string Original = Header + "Keep protected. Incorrect and unnecessarily verbose instruction.\n";
    private const string Better = Header + "Keep protected. Correct.\n";
    private SkillVersionStore Store => new(_root);
    private static SkillEvolutionPlan Plan => new("repair", "stable-holdout-v1", "checks-v1",
        [new("d1", "development one"), new("d2", "development two")],
        [new("v1", "secret validation one"), new("v2", "secret validation two")])
        { MaximumRounds = 1, Repeats = 2, ProtectedFragments = ["Keep protected."] };
    private async Task<SkillVersion> Setup()
    {
        var version = await Store.ImportAsync(Original);
        await Store.ActivateAsync(version, 0, "Initial");
        return version;
    }
    private static SkillCandidateProposal Proposal(SkillCandidateRequest r, string text = Better) => new(text, "Correct the observed failure", r.Failures.Select(f => f.TaskId).Distinct().ToArray());
    private static SkillTaskResult Result(bool pass, bool complete = true) => new(complete, pass, "Observed output failed a host check", "artifact/output.json");
    private static Task<SkillTaskResult> Normal(SkillEvaluationRequest r, CancellationToken ct) => Task.FromResult(Result(
        r.SkillMarkdown is null || r.SkillMarkdown == Better || r.Task.Id.StartsWith('v')));
    private sealed class Generator(Func<SkillCandidateRequest, CancellationToken, Task<SkillCandidateProposal>> call) : ISkillCandidateGenerator
    { public Task<SkillCandidateProposal> ProposeAsync(SkillCandidateRequest r, CancellationToken ct) => call(r, ct); }
    private sealed class Evaluator(Func<SkillEvaluationRequest, CancellationToken, Task<SkillTaskResult>> call) : ISkillTaskEvaluator
    { public Task<SkillTaskResult> EvaluateAsync(SkillEvaluationRequest r, CancellationToken ct) => call(r, ct); }
    private SkillEvolutionEngine Engine(Func<SkillEvaluationRequest, CancellationToken, Task<SkillTaskResult>>? eval = null,
        Func<SkillCandidateRequest, CancellationToken, Task<SkillCandidateProposal>>? gen = null) => new(Store,
            new Generator(gen ?? ((r, _) => Task.FromResult(Proposal(r)))), new Evaluator(eval ?? Normal));

    [Fact]
    public async Task Automatic_promotion_is_persisted_and_existing_sessions_remain_pinned()
    {
        var original = await Setup();
        var pinned = await Store.BindSessionAsync("old", "repair");
        var calls = new List<SkillEvaluationRequest>();
        var generated = 0;
        var result = await Engine(async (r, ct) => { calls.Add(r); return await Normal(r, ct); }, (r, _) =>
        {
            generated++;
            Assert.All(r.Failures, f => Assert.StartsWith("d", f.TaskId));
            Assert.DoesNotContain("secret validation", System.Text.Json.JsonSerializer.Serialize(r));
            return Task.FromResult(Proposal(r));
        }).RunAsync(Plan);
        Assert.Equal(SkillEvolutionOutcome.Promoted, result.Outcome);
        Assert.Equal(2, result.ActivatedRevision);
        Assert.Equal(20, result.TaskExecutions);
        Assert.Equal(1, generated);
        Assert.Equal(calls.Count, calls.Select(c => c.TrialId).Distinct().Count());
        Assert.Equal(original, pinned.Binding.Version);
        Assert.Equal(original, (await Store.BindSessionAsync("old", "repair")).Binding.Version);
        Assert.Equal(result.Candidate, (await Store.BindSessionAsync("new", "repair")).Binding.Version);
        Assert.Contains("finished", await File.ReadAllTextAsync(Path.Combine(_root, "runs", result.RunId, "journal.json")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task No_gain_or_bare_regression_never_activates(bool bareRegression)
    {
        var original = await Setup();
        var result = await Engine((r, _) => Task.FromResult(Result(bareRegression && r.SkillMarkdown is null)))
            .RunAsync(Plan with { AllowShorterTie = false });
        Assert.Equal(SkillEvolutionOutcome.NoImprovement, result.Outcome);
        Assert.Equal(original, (await Store.GetActiveAsync("repair"))!.Version);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "evaluations")));
    }

    [Theory]
    [InlineData(true, SkillEvolutionOutcome.Promoted)]
    [InlineData(false, SkillEvolutionOutcome.NoImprovement)]
    public async Task Shorter_tie_is_an_explicit_policy(bool allow, SkillEvolutionOutcome expected)
    {
        await Setup();
        var result = await Engine((r, _) => Task.FromResult(Result(false))).RunAsync(Plan with { AllowShorterTie = allow });
        Assert.Equal(expected, result.Outcome);
    }

    [Theory]
    [InlineData("baseline", SkillEvolutionOutcome.IncompleteEvaluation)]
    [InlineData("candidate", SkillEvolutionOutcome.NoImprovement)]
    [InlineData("validation", SkillEvolutionOutcome.IncompleteEvaluation)]
    public async Task Incomplete_checks_cannot_promote(string stage, SkillEvolutionOutcome expected)
    {
        var original = await Setup();
        int generated = 0;
        var result = await Engine(async (r, ct) =>
        {
            if (stage == "baseline" && r.SkillMarkdown is null || stage == "candidate" && r.SkillMarkdown == Better
                || stage == "validation" && r.Task.Id.StartsWith('v')) return Result(false, false);
            return await Normal(r, ct);
        }, (r, _) => { generated++; return Task.FromResult(Proposal(r)); }).RunAsync(Plan);
        Assert.Equal(expected, result.Outcome);
        Assert.Equal(original, (await Store.GetActiveAsync("repair"))!.Version);
        if (stage == "baseline") Assert.Equal(0, generated);
    }

    [Fact]
    public async Task Validation_regression_consumes_holdout_and_never_reaches_generator_again()
    {
        var original = await Setup();
        int generated = 0;
        var result = await Engine(async (r, ct) => r.Task.Id == "v1" && r.SkillMarkdown == Better ? Result(false) : await Normal(r, ct),
            (r, _) => { generated++; return Task.FromResult(Proposal(r)); }).RunAsync(Plan);
        Assert.Equal(SkillEvolutionOutcome.ValidationRejected, result.Outcome);
        Assert.Equal(1, generated);
        var second = await Engine((_, _) => throw new Exception("Must not run"), (_, _) => throw new Exception("Must not generate")).RunAsync(Plan);
        Assert.Equal(SkillEvolutionOutcome.EvaluationSetAlreadyUsed, second.Outcome);
        Assert.Equal(original, (await Store.GetActiveAsync("repair"))!.Version);
    }

    [Fact]
    public async Task Concurrent_manual_activation_cannot_be_overwritten()
    {
        await Setup();
        var manual = await Store.ImportAsync(Header + "Operator decision\n");
        bool changed = false;
        var result = await Engine(async (r, ct) =>
        {
            if (!changed && r.Task.Id.StartsWith('v')) { await Store.ActivateAsync(manual, 1, "Manual"); changed = true; }
            return await Normal(r, ct);
        }).RunAsync(Plan);
        Assert.Equal(SkillEvolutionOutcome.ActivationConflict, result.Outcome);
        Assert.Equal(manual, (await Store.GetActiveAsync("repair"))!.Version);
    }

    [Fact]
    public async Task Candidate_only_does_not_change_active_pointer()
    {
        var original = await Setup();
        var result = await Engine().RunAsync(Plan with { Promotion = SkillPromotionMode.CandidateOnly });
        Assert.Equal(SkillEvolutionOutcome.ValidatedCandidate, result.Outcome);
        Assert.NotNull(result.Candidate);
        Assert.Equal(original, (await Store.GetActiveAsync("repair"))!.Version);
    }

    [Fact]
    public async Task Cancellation_during_validation_consumes_set_and_retains_original()
    {
        var original = await Setup();
        using var stop = new CancellationTokenSource();
        var result = await Engine(async (r, ct) =>
        {
            if (r.Task.Id.StartsWith('v')) { stop.Cancel(); ct.ThrowIfCancellationRequested(); }
            return await Normal(r, ct);
        }).RunAsync(Plan, stop.Token);
        Assert.Equal(SkillEvolutionOutcome.Cancelled, result.Outcome);
        Assert.Equal(original, (await Store.GetActiveAsync("repair"))!.Version);
        Assert.Equal(SkillEvolutionOutcome.EvaluationSetAlreadyUsed, (await Engine().RunAsync(Plan)).Outcome);
    }

    [Fact]
    public async Task Timeout_returns_even_if_callback_ignores_cancellation()
    {
        var original = await Setup();
        var never = new TaskCompletionSource<SkillTaskResult>();
        var result = await Engine((_, _) => never.Task).RunAsync(Plan with { Timeout = TimeSpan.FromMilliseconds(100) });
        Assert.Equal(SkillEvolutionOutcome.Cancelled, result.Outcome);
        Assert.Equal(original, (await Store.GetActiveAsync("repair"))!.Version);
    }

    [Theory]
    [InlineData("metadata")]
    [InlineData("protected")]
    [InlineData("resources")]
    [InlineData("evidence")]
    [InlineData("empty-body")]
    public async Task Invalid_proposals_stop_after_two_rejections_without_validation(string kind)
    {
        await Setup();
        int count = 0;
        var result = await Engine(gen: (r, _) =>
        {
            count++;
            var text = kind switch
            {
                "metadata" => Better.Replace("custom: keep", "custom: changed"),
                "protected" => Better.Replace("Keep protected.", "Removed."),
                "resources" => Better + "Read scripts/new.py",
                "empty-body" => Header,
                _ => Better
            };
            return Task.FromResult(kind == "evidence" ? new SkillCandidateProposal(text, "Unsupported", ["v1"]) : Proposal(r, text));
        }).RunAsync(Plan with { MaximumRounds = 3, ProtectedFragments = kind == "empty-body" ? [] : Plan.ProtectedFragments });
        Assert.Equal(SkillEvolutionOutcome.NoImprovement, result.Outcome);
        Assert.Equal(2, count);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "evaluations")));
    }

    [Fact]
    public async Task Missing_evidence_fails_closed()
    {
        await Setup();
        var result = await Engine((_, _) => Task.FromResult(new SkillTaskResult(true, true, "", ""))).RunAsync(Plan);
        Assert.Equal(SkillEvolutionOutcome.Failed, result.Outcome);
        Assert.Equal(1, (await Store.GetActiveAsync("repair"))!.Revision);
    }

    [Fact]
    public async Task Budget_and_split_checks_happen_before_any_callback()
    {
        await Setup();
        var engine = Engine((_, _) => throw new Exception("Unexpected"));
        await Assert.ThrowsAsync<ArgumentException>(() => engine.RunAsync(Plan with { MaximumTaskExecutions = 1 }));
        await Assert.ThrowsAsync<ArgumentException>(() => engine.RunAsync(Plan with { ValidationTasks = Plan.DevelopmentTasks }));
    }

    [Fact]
    public async Task Plan_is_frozen_before_callbacks_mutate_host_collections()
    {
        await Setup();
        var tasks = Plan.ValidationTasks.ToArray();
        bool changed = false;
        var result = await Engine(async (r, ct) =>
        {
            if (!changed) { tasks[0] = new("d1", "tampered"); changed = true; }
            Assert.NotEqual("tampered", r.Task.Prompt);
            return await Normal(r, ct);
        }).RunAsync(Plan with { ValidationTasks = tasks });
        Assert.Equal(SkillEvolutionOutcome.Promoted, result.Outcome);
    }

    [Fact]
    public async Task Aggregate_gain_cannot_hide_regression_on_an_individual_task()
    {
        await Setup();
        var result = await Engine((r, _) => Task.FromResult(Result(r.SkillMarkdown switch
        {
            null => false,
            Better => r.Task.Id != "d1",
            _ => r.Task.Id == "d1"
        }))).RunAsync(Plan);
        Assert.Equal(SkillEvolutionOutcome.NoImprovement, result.Outcome);
        Assert.Equal(1, (await Store.GetActiveAsync("repair"))!.Revision);
    }

    [Fact]
    public async Task Concurrent_runs_cannot_both_use_the_same_validation_set()
    {
        await Setup();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int arrivals = 0;
        var generator = new Generator(async (r, ct) =>
        {
            if (Interlocked.Increment(ref arrivals) == 2) ready.SetResult();
            await ready.Task.WaitAsync(ct);
            return Proposal(r);
        });
        var first = new SkillEvolutionEngine(Store, generator, new Evaluator(Normal));
        var second = new SkillEvolutionEngine(Store, generator, new Evaluator(Normal));
        var results = await Task.WhenAll(first.RunAsync(Plan), second.RunAsync(Plan));
        Assert.Single(results, r => r.Outcome == SkillEvolutionOutcome.Promoted);
        Assert.Single(results, r => r.Outcome == SkillEvolutionOutcome.EvaluationSetAlreadyUsed);
        Assert.Equal(2, (await Store.GetActiveAsync("repair"))!.Revision);
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
