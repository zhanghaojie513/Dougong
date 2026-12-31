using System.Text.Json;
using Dougong.Evolution;

namespace Dougong.Evolution.Tests;
public sealed class HarnessEvolutionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "harness-evolve-" + Guid.NewGuid().ToString("N"));
    private HarnessBundleStore Store => new(_root);
    private static HarnessEvolutionPlan Plan => new("application", "unseen-v1", "host-checks-v1",
        [new("d1", "development one"), new("d2", "development two")], [new("v1", "secret holdout one"), new("v2", "secret holdout two")])
        { MaximumRounds = 1, Repeats = 1 };
    private async Task<HarnessBundleVersion> Setup()
    { var v = await Store.ImportAsync(HarnessBundleTests.Bundle("old")); await Store.ActivateAsync(v, 0, "initial"); return v; }
    private static bool Candidate(HarnessEvaluationRequest r) => r.Bundle.Assets.Any(a => a.Kind == HarnessAssetKind.SystemPrompt && a.Content == "new");
    private static HarnessTaskEvaluation Evaluation(bool pass, bool complete = true, decimal cost = 0.001m, long? tokens = 100, decimal time = 1)
        => new(complete, pass, [new("task", pass, "check.json")], new(pass ? 1 : 0, time, new(tokens, cost, "USD")), "host check result", "run.json");
    private sealed class Eval(Func<HarnessEvaluationRequest, CancellationToken, Task<HarnessTaskEvaluation>> f) : IHarnessBundleEvaluator
    { public Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest r, CancellationToken ct) => f(r, ct); }
    private sealed class Optimize(Func<HarnessOptimizationRequest, HarnessOptimizationProposal> f) : IHarnessBundleOptimizer
    { public Task<HarnessOptimizationProposal> ProposeAsync(HarnessOptimizationRequest r, CancellationToken ct) => Task.FromResult(f(r)); }
    private static HarnessOptimizationProposal Proposal(HarnessOptimizationRequest r) => new(HarnessBundleTests.Bundle("new"), "Fix observed completion failure",
        r.Observations.Select(f => f.TaskId).Distinct().ToArray(), new(10, 0.0001m, "USD"));
    private HarnessEvolutionEngine Engine(Func<HarnessEvaluationRequest, CancellationToken, Task<HarnessTaskEvaluation>>? eval = null,
        Func<HarnessOptimizationRequest, HarnessOptimizationProposal>? optimizer = null) => new(Store, new Optimize(optimizer ?? Proposal),
            new Eval(eval ?? ((r, _) => Task.FromResult(Evaluation(Candidate(r) || r.Task.Id.StartsWith('v'))))));
    private sealed class NoGainHost : IRepositorySandbox
    {
        public Task<RepositoryAttempt> GenerateAsync(HarnessEvaluationRequest request,CancellationToken ct) =>
            Task.FromResult(new RepositoryAttempt("edit",new(50,0.001m,"USD")));

        public Task<RepositoryTestReplay> ReplayAsync(HarnessEvaluationTask task,string? change,CancellationToken ct) =>
            Task.FromResult(new RepositoryTestReplay("tree","tests",task.Id,change ?? "",
                [new("old","passed","",true,false), new("issue","failed","assert",true,true)]));
    }

    [Fact]
    public async Task RepositoryLossStopsFurtherPaidProposals()
    {
        await Store.ActivateAsync(await Store.ImportAsync(HarnessBundleTests.Bundle("old",["behavior"])),0,"initial");
        int calls = 0;
        var optimizer = new Optimize(request =>
        {
            calls++;
            return Proposal(request) with { Bundle = HarnessBundleTests.Bundle("new" + calls,["behavior"]) };
        });
        var engine = new HarnessEvolutionEngine(Store,optimizer,new RepositoryEvidenceEvaluator(new NoGainHost()));
        var result = await engine.RunAsync(Plan with { MaximumRounds = 3 });
        Assert.Equal(HarnessEvolutionOutcome.NoImprovement,result.Outcome);
        Assert.Equal(1,calls);
        Assert.Equal(210,result.KnownTokens);
        Assert.Equal(4,result.TaskExecutions);
    }

    [Fact]
    public async Task Real_bundle_evolution_keeps_holdout_out_of_optimizer_and_activates_atomically()
    {
        var old = await Setup(); var pinned = await Store.BindSessionAsync("old", "application");
        var result = await Engine(optimizer: r => { Assert.DoesNotContain("secret holdout", JsonSerializer.Serialize(r)); return Proposal(r); }).RunAsync(Plan);
        Assert.Equal(HarnessEvolutionOutcome.Promoted, result.Outcome); Assert.Equal(8, result.TaskExecutions);
        Assert.Equal(810, result.KnownTokens); Assert.Equal(0.0081m, result.KnownCost);
        Assert.Equal(result.Candidate, (await Store.GetActiveAsync("application"))!.Version);
        Assert.Equal(old, (await Store.BindSessionAsync("old", "application")).Binding.Version);
        Assert.Equal(old, pinned.Binding.Version);
    }
    [Theory]
    [InlineData("cost")]
    [InlineData("tokens")]
    [InlineData("time")]
    public async Task Quality_improvement_cannot_hide_resource_regression(string resource)
    {
        var original = await Setup();
        var result = await Engine((r, _) => Task.FromResult(Evaluation(Candidate(r), cost: resource == "cost" && Candidate(r) ? 0.002m : 0.001m,
            tokens: resource == "tokens" && Candidate(r) ? 200 : 100, time: resource == "time" && Candidate(r) ? 2 : 1))).RunAsync(Plan);
        Assert.Equal(HarnessEvolutionOutcome.NoImprovement, result.Outcome);
        Assert.Equal(original, (await Store.GetActiveAsync("application"))!.Version);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "evaluations")));
    }
    [Fact]
    public async Task Per_check_regression_is_rejected_even_when_quality_increases()
    {
        await Setup();
        var result = await Engine((r, _) => Task.FromResult(new HarnessTaskEvaluation(true, false,
            [new("task", Candidate(r), "task"), new("preserved", !Candidate(r), "stable")],
            new(Candidate(r) ? 1 : 0, 1, new(100, 0.001m, "USD")), "actual checks", "artifact"))).RunAsync(Plan);
        Assert.Equal(HarnessEvolutionOutcome.NoImprovement, result.Outcome);
    }
    [Fact]
    public async Task Unpriced_or_unreported_usage_fails_closed()
    {
        await Setup();
        var r = await Engine((_, _) => Task.FromResult(Evaluation(false, tokens: null))).RunAsync(Plan);
        Assert.Equal(HarnessEvolutionOutcome.BudgetExceeded, r.Outcome); Assert.Equal(1, (await Store.GetActiveAsync("application"))!.Revision);
    }
    [Fact]
    public async Task Generator_cost_is_included_in_the_campaign_budget()
    {
        await Setup();
        var r = await Engine(optimizer: input => Proposal(input) with { Usage = new(10, 0.1m, "USD") }).RunAsync(Plan with { MaximumCampaignCost = 0.05m });
        Assert.Equal(HarnessEvolutionOutcome.BudgetExceeded, r.Outcome); Assert.Equal(2, r.TaskExecutions); Assert.Equal(0.102m, r.KnownCost);
    }
    [Fact]
    public async Task Incomplete_baseline_does_not_generate_a_candidate()
    {
        await Setup();
        var r = await Engine((_, _) => Task.FromResult(Evaluation(false, complete: false)), _ => throw new Exception("No generator")) .RunAsync(Plan);
        Assert.Equal(HarnessEvolutionOutcome.IncompleteEvaluation, r.Outcome);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Holdout_behavior_or_cost_rejection_consumes_the_set(bool cost)
    {
        await Setup();
        var r = await Engine((request, _) =>
        {
            var validation = request.Task.Id.StartsWith('v'); var candidate = Candidate(request);
            return Task.FromResult(Evaluation(validation && candidate && !cost ? false : validation || candidate,
                cost: validation && candidate && cost ? 0.002m : 0.001m));
        }).RunAsync(Plan);
        Assert.Equal(HarnessEvolutionOutcome.ValidationRejected, r.Outcome);
        var again = await Engine((_, _) => throw new Exception("Must not reuse holdout")).RunAsync(Plan);
        Assert.Equal(HarnessEvolutionOutcome.EvaluationSetAlreadyUsed, again.Outcome);
    }
    [Fact]
    public async Task Development_rejection_does_not_consume_individual_holdout_evidence()
    {
        await Setup();
        var plan = Plan with { ValidationEvidenceIds = ["holdout-one", "holdout-two"], Promotion = HarnessPromotionMode.CandidateOnly };
        var rejected = await Engine((_, _) => Task.FromResult(Evaluation(false))).RunAsync(plan);
        Assert.Equal(HarnessEvolutionOutcome.NoImprovement, rejected.Outcome);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "evaluations")));
        var accepted = await Engine().RunAsync(plan);
        Assert.Equal(HarnessEvolutionOutcome.ValidatedCandidate, accepted.Outcome);
    }
    [Fact]
    public async Task Concurrent_partially_overlapping_sets_claim_evidence_once_without_burning_disjoint_evidence()
    {
        await Setup();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); int arrivals = 0;
        var engine = Engine(async (r, ct) =>
        {
            // Synchronize both runs before either can claim validation.
            if (r.Task.Id == "d2" && Candidate(r))
            {
                if (Interlocked.Increment(ref arrivals) == 2) ready.SetResult();
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            }
            return Evaluation(Candidate(r) || r.Task.Id.StartsWith('v'));
        });
        var a = Plan with { EvaluationSetId = "overlap-a", ValidationEvidenceIds = ["shared", "only-a"], Promotion = HarnessPromotionMode.CandidateOnly };
        var b = a with { EvaluationSetId = "overlap-b", ValidationEvidenceIds = ["shared", "only-b"] };
        var results = await Task.WhenAll(engine.RunAsync(a), engine.RunAsync(b));
        Assert.Single(results, r => r.Outcome == HarnessEvolutionOutcome.ValidatedCandidate);
        Assert.Single(results, r => r.Outcome == HarnessEvolutionOutcome.EvaluationSetAlreadyUsed);
        Assert.Equal(12, results.Sum(r => r.TaskExecutions));
        var unused = results[0].Outcome == HarnessEvolutionOutcome.ValidatedCandidate ? "only-b" : "only-a";
        var fresh = await Engine().RunAsync(a with { EvaluationSetId = "fresh", ValidationEvidenceIds = [unused, "new-evidence"] });
        Assert.Equal(HarnessEvolutionOutcome.ValidatedCandidate, fresh.Outcome);
    }
    [Fact]
    public async Task Concurrent_operator_activation_is_retained()
    {
        await Setup(); var manual = await Store.ImportAsync(HarnessBundleTests.Bundle("manual")); bool changed = false;
        var r = await Engine(async (request, _) =>
        {
            if (request.Task.Id.StartsWith('v') && !changed) { await Store.ActivateAsync(manual, 1, "operator"); changed = true; }
            return Evaluation(Candidate(request) || request.Task.Id.StartsWith('v'));
        }).RunAsync(Plan);
        Assert.Equal(HarnessEvolutionOutcome.ActivationConflict, r.Outcome); Assert.Equal(manual, (await Store.GetActiveAsync("application"))!.Version);
    }
    [Fact]
    public async Task Candidate_cannot_remove_required_completion_checks()
    {
        await Setup();
        var r = await Engine(optimizer: input => Proposal(input) with { Bundle = HarnessBundleTests.Bundle("new", ["different"]) }).RunAsync(Plan);
        Assert.Equal(HarnessEvolutionOutcome.NoImprovement, r.Outcome); Assert.Equal(2, r.TaskExecutions);
    }
    [Theory]
    [InlineData("development-grounding")]
    [InlineData("identity-and-required-checks")]
    [InlineData("distinct-content")]
    public async Task Rejected_candidate_journal_identifies_rule_without_evaluating_or_claiming_holdout(string rule)
    {
        var original = await Setup();
        var result = await Engine(optimizer: input => rule switch
        {
            "development-grounding" => Proposal(input) with { SourceTaskIds = ["unavailable"] },
            "identity-and-required-checks" => Proposal(input) with { Bundle = HarnessBundleTests.Bundle("new", ["different"]) },
            _ => Proposal(input) with { Bundle = input.CurrentBundle },
        }).RunAsync(Plan);
        Assert.Equal(HarnessEvolutionOutcome.NoImprovement, result.Outcome);
        Assert.Equal(2, result.TaskExecutions);
        Assert.Equal(210, result.KnownTokens);
        Assert.Equal(original, (await Store.GetActiveAsync("application"))!.Version);
        using var journal = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(_root, "runs", result.RunId, "journal.json")));
        Assert.Equal("Invalid candidate [" + rule + "]: InvalidDataException",
            journal.RootElement.GetProperty("rounds")[0].GetProperty("reason").GetString());
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "evaluations")));
    }
    [Fact]
    public async Task Candidate_only_and_cancellation_never_activate()
    {
        var original = await Setup();
        Assert.Equal(HarnessEvolutionOutcome.ValidatedCandidate, (await Engine().RunAsync(Plan with { Promotion = HarnessPromotionMode.CandidateOnly })).Outcome);
        Assert.Equal(original, (await Store.GetActiveAsync("application"))!.Version);
        var never = new TaskCompletionSource<HarnessTaskEvaluation>();
        var r = await Engine((_, _) => never.Task).RunAsync(Plan with { EvaluationSetId = "new-set", Timeout = TimeSpan.FromMilliseconds(100) });
        Assert.Equal(HarnessEvolutionOutcome.Cancelled, r.Outcome);
    }
    [Fact]
    public async Task Invalid_task_budget_is_rejected_before_callbacks()
    {
        await Setup();
        await Assert.ThrowsAsync<ArgumentException>(() => Engine().RunAsync(Plan with { MaximumTaskExecutions = 1 }));
    }
    [Theory]
    [InlineData(true, HarnessEvolutionOutcome.Promoted)]
    [InlineData(false, HarnessEvolutionOutcome.NoImprovement)]
    public async Task Efficiency_can_improve_a_solved_task_without_lowering_quality(bool reduce, HarnessEvolutionOutcome expected)
    {
        await Setup();
        var result = await Engine((r, _) => Task.FromResult(Evaluation(true, tokens: Candidate(r) && reduce ? 50 : 100))).RunAsync(
            Plan with { Objective = HarnessOptimizationObjective.ResourceEfficiency });
        Assert.Equal(expected, result.Outcome);
    }
    [Fact]
    public async Task Automatic_bundle_changes_cannot_expand_tool_access_without_host_envelope()
    {
        await Setup();
        var r = await Engine(optimizer: input => Proposal(input) with { Bundle = HarnessBundleTests.Bundle("new", tools: ["shell"]) }).RunAsync(Plan);
        Assert.Equal(HarnessEvolutionOutcome.NoImprovement, r.Outcome);
        Assert.Equal(2, r.TaskExecutions);
    }
    [Fact]
    public async Task Quality_objective_can_improve_passing_work_that_still_has_a_measured_quality_gap()
    {
        await Setup();
        var result = await Engine((r, _) => Task.FromResult(Evaluation(true) with
        { Metrics = new(Candidate(r) ? 1 : 0.5m, 1, new(100, 0.001m, "USD")) })).RunAsync(Plan);
        Assert.Equal(HarnessEvolutionOutcome.Promoted, result.Outcome);
    }
    [Fact]
    public async Task Rejected_development_results_and_passed_checks_reach_the_next_optimizer_round_without_holdout()
    {
        await Setup(); int calls = 0;
        var result = await Engine((r, _) => Task.FromResult(Evaluation(r.Task.Id == "d2" || r.Task.Id.StartsWith('v') || Candidate(r),
            tokens: r.Bundle.Assets.Any(a => a.Content == "expensive") ? 300 : 100)), r =>
        {
            Assert.DoesNotContain("secret holdout", JsonSerializer.Serialize(r));
            Assert.Contains(r.ProtectedObservations, o => o.TaskId == "d2" && o.Passed);
            if (++calls == 1)
            {
                Assert.Empty(r.PreviousAttempts);
                return Proposal(r) with { Bundle = HarnessBundleTests.Bundle("expensive") };
            }
            var attempt = Assert.Single(r.PreviousAttempts);
            Assert.False(attempt.Kept);
            Assert.Contains("token-ratio-exceeded", attempt.Reason);
            Assert.Equal(2, attempt.Observations.Count);
            Assert.Contains(attempt.Observations, o => o.TaskId == "d1" && !o.Passed && o.Metrics!.Usage.Tokens == 300);
            return Proposal(r);
        }).RunAsync(Plan with { MaximumRounds = 3 });
        Assert.Equal(2, calls);
        Assert.Equal(HarnessEvolutionOutcome.Promoted, result.Outcome);
        Assert.Equal(10, result.TaskExecutions);
    }

    [Fact]
    public async Task Invalid_generator_output_is_charged_and_returned_as_feedback_inside_existing_round_budget()
    {
        await Setup(); int calls = 0;
        var result = await Engine(optimizer: r =>
        {
            if (++calls == 1) return new(r.CurrentBundle, "", [], new(17, 0.0001m, "USD")) { RejectionRule = "evidence-role" };
            var rejected = Assert.Single(r.PreviousAttempts);
            Assert.Null(rejected.Bundle); Assert.Empty(rejected.Observations);
            Assert.Contains("optimizer-output:evidence-role", rejected.Reason);
            return Proposal(r);
        }).RunAsync(Plan with { MaximumRounds = 3 });
        Assert.Equal(HarnessEvolutionOutcome.Promoted, result.Outcome);
        Assert.Equal(827, result.KnownTokens); Assert.Equal(8, result.TaskExecutions); Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Structured_execution_counterexamples_reach_optimizer_without_validation_leakage()
    {
        await Setup(); bool observed = false;
        var result = await Engine((r, _) => Task.FromResult(Evaluation(Candidate(r) || r.Task.Id.StartsWith('v')) with
        { ExecutionEvidence = JsonSerializer.SerializeToElement(new { task = r.Task.Id, modelClaim = "snapshot is immutable", actual = "exposed value mutated" }) }), r =>
        {
            Assert.DoesNotContain("secret holdout", JsonSerializer.Serialize(r));
            foreach (var observation in r.Observations)
            {
                Assert.Equal(observation.TaskId, observation.ExecutionEvidence!.Value.GetProperty("task").GetString());
                Assert.Equal("exposed value mutated", observation.ExecutionEvidence.Value.GetProperty("actual").GetString());
            }
            observed = true; return Proposal(r);
        }).RunAsync(Plan);
        Assert.True(observed); Assert.Equal(HarnessEvolutionOutcome.Promoted, result.Outcome);
    }
    [Fact]
    public async Task Oversize_execution_evidence_is_rejected_before_optimizer_or_promotion()
    {
        var original = await Setup();
        var result = await Engine((_, _) => Task.FromResult(Evaluation(false) with
        { ExecutionEvidence = JsonSerializer.SerializeToElement(new { text = new string('x', 17000) }) }), _ => throw new Exception("No optimizer")).RunAsync(Plan);
        Assert.Equal(HarnessEvolutionOutcome.Failed, result.Outcome);
        Assert.Equal(original, (await Store.GetActiveAsync("application"))!.Version);
    }

    [Fact]
    public async Task Protocol_failure_after_one_measured_rejection_can_use_the_third_existing_round()
    {
        await Setup(); int calls = 0;
        var result = await Engine((r, _) => Task.FromResult(Evaluation(Candidate(r) || r.Task.Id == "d2" || r.Task.Id.StartsWith('v'))), r =>
        {
            calls++;
            if (calls == 1) return Proposal(r) with { Bundle = HarnessBundleTests.Bundle("no-gain") };
            if (calls == 2) return new(r.CurrentBundle, "", [], new(17, 0.0001m, "USD")) { RejectionRule = "invalid-json" };
            Assert.Equal(2, r.PreviousAttempts.Count); Assert.Equal(2, r.PreviousAttempts[0].Observations.Count); Assert.Empty(r.PreviousAttempts[1].Observations);
            return Proposal(r);
        }).RunAsync(Plan with { MaximumRounds = 3 });
        Assert.Equal(3, calls); Assert.Equal(3, result.Rounds); Assert.Equal(10, result.TaskExecutions);
        Assert.Equal(HarnessEvolutionOutcome.Promoted, result.Outcome); Assert.Equal(1037, result.KnownTokens);
    }

    public void Dispose() { OwnedTestDirectory.Delete(_root); }

    [Fact]
    public async Task TransferCannotMaskOneExpensiveDomainOrReuseEvidence()
    {
        await Setup();
        var parent=await Engine().RunAsync(Plan);
        Assert.Equal(HarnessEvolutionOutcome.Promoted,parent.Outcome);
        var engine=Engine((r,_)=>Task.FromResult(Evaluation(true,
            time:r.Task.Id=="pay" && Candidate(r) ? 1.4m : 1m)),_=>throw new InvalidOperationException("No generation"));
        Task<HarnessEvolutionResult> Verify(string domain)=>engine.EvaluateTransferAsync(parent.RunId,"docs",
            "transfer","host",[new("pay","payroll"),new("fx","rates")],["p","f"],
            new Dictionary<string,string>{{"pay",domain},{"fx","finance"}});
        await Assert.ThrowsAsync<ArgumentException>(()=>Verify("docs"));
        Assert.Equal(HarnessEvolutionOutcome.ValidationRejected,(await Verify("payroll")).Outcome);
        Assert.Equal(HarnessEvolutionOutcome.EvaluationSetAlreadyUsed,(await Verify("payroll")).Outcome);
        Assert.Equal(parent.Candidate,(await Store.GetActiveAsync("application"))!.Version);
    }
}
