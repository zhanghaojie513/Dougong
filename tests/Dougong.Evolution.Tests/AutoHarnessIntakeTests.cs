using System.Text.Json;
using Dougong.Agent;
using Dougong.Evolution;

namespace Dougong.Evolution.Tests;

public sealed class AutoHarnessIntakeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "auto-harness-tests-" + Guid.NewGuid().ToString("N"));
    private string Queue => Path.Combine(_root, "queue");
    private static AutoHarnessPolicy Policy => new("test-policy-v1");
    private static JsonElement J(object value) => JsonSerializer.SerializeToElement(value);
    private async Task<IAgentStore> Session(bool terminal = true, bool pending = false, string outcome = "Succeeded", bool effects = false)
    {
        Directory.CreateDirectory(_root);
        var store = await JsonlAgentStore.OpenAsync(Path.Combine(_root, Guid.NewGuid() + ".jsonl"), "session");
        await store.CommitAsync(new(0, StoreRecordKind.UserInput, J("Complete with an executable check")));
        await store.CommitAsync(new(0, StoreRecordKind.ModelResponse, J(new { text = "Done" })));
        if (pending || outcome != "Succeeded")
        {
            await store.CommitAsync(new(0, StoreRecordKind.ToolCallStarted, J(new { id = "call", tool = "check", mayHaveIrreversibleEffects = effects })));
            if (!pending) await store.CommitAsync(new(0, StoreRecordKind.ToolCallCompleted, J(new { id = "call", tool = "check", outcome, content = "check result" })));
        }
        if (terminal) await store.CommitAsync(new(0, StoreRecordKind.RunFinished, J(new { outcome = "Completed" })));
        return store;
    }
    private JsonlMessageFeedbackStore Feedback() => new(Path.Combine(_root, Guid.NewGuid() + ".feedback"));
    private static Task<FeedbackPutResult> Negative(IMessageFeedbackStore f, long sequence = 2, FeedbackCategory? category = null)
        => f.PutAsync(new(sequence, FeedbackRating.Negative, "Host check did not run", category));
    private sealed class Diagnose(Func<HarnessEvidence, HarnessDiagnosis> fn) : IHarnessDiagnoser
    {
        public Task<HarnessDiagnosis> DiagnoseAsync(HarnessEvidence evidence, CancellationToken ct) => Task.FromResult(fn(evidence));
    }
    private sealed class Plan(Func<HarnessEvidence, HarnessDiagnosis, Task<HarnessChangeProposal>> fn) : IHarnessChangePlanner
    {
        public Task<HarnessChangeProposal> ProposeAsync(HarnessEvidence e, HarnessDiagnosis d, CancellationToken ct) => fn(e, d);
    }
    private static IHarnessDiagnoser Route(HarnessRoute route) => new Diagnose(_ => new(route, "Host identified issue from committed response", [2]));
    private static IHarnessChangePlanner Planner(HarnessAssetKind kind) => new Plan((_, _) => Task.FromResult(new HarnessChangeProposal(
        "Require executable evidence before completion", [2], [new(kind, "host/profile", "A proposed change, not an active setting")])));

    [Fact]
    public async Task Application_can_propose_a_completion_check_without_rewriting_a_skill()
    {
        await using var store = await Session(); using var f = Feedback(); await Negative(f);
        var result = await new AutoHarnessIntake(Queue, Route(HarnessRoute.Application), Planner(HarnessAssetKind.CompletionCheck)).ProcessAsync(store, f, Policy);
        var item = Assert.Single(result.Items);
        Assert.True(result.Complete); Assert.Equal(HarnessIntakeOutcome.ReviewReady, item.Outcome);
        Assert.True(item.RequiresEvaluation); Assert.False(item.RequiresCodeReview);
        using var proposal = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(item.Directory, "proposal.json")));
        Assert.Equal((int)HarnessAssetKind.CompletionCheck, proposal.RootElement.GetProperty("changes")[0].GetProperty("kind").GetInt32());
        Assert.False(Directory.Exists(Path.Combine(Queue, "active")));
        Assert.False(File.Exists("host/profile"));
    }

    [Fact]
    public async Task Sdk_issue_selects_review_only_patch_lane_and_never_calls_application_planner()
    {
        await using var store = await Session(); using var f = Feedback(); await Negative(f);
        var app = new Plan((_, _) => throw new Exception("Wrong lane"));
        var item = Assert.Single((await new AutoHarnessIntake(Queue, Route(HarnessRoute.Sdk), app, Planner(HarnessAssetKind.SdkPatch)).ProcessAsync(store, f, Policy)).Items);
        Assert.Equal(HarnessIntakeOutcome.ReviewReady, item.Outcome); Assert.True(item.RequiresCodeReview);
        Assert.True(File.Exists(Path.Combine(item.Directory, "evidence.json")));
        var duplicate = Assert.Single((await new AutoHarnessIntake(Queue, Route(HarnessRoute.Sdk), app, Planner(HarnessAssetKind.SdkPatch)).ProcessAsync(store, f, Policy)).Items);
        Assert.Equal(HarnessIntakeOutcome.AlreadyProcessed, duplicate.Outcome);
        Assert.True(duplicate.RequiresCodeReview); Assert.True(duplicate.RequiresEvaluation);
        Assert.Equal(HarnessRoute.Sdk, duplicate.Route);
    }

    [Theory]
    [InlineData(FeedbackCategory.ServiceStability, HarnessRoute.Environment)]
    [InlineData(FeedbackCategory.ProductInteraction, HarnessRoute.Preference)]
    [InlineData(FeedbackCategory.TaskResult, HarnessRoute.Investigate)]
    public async Task A_feedback_category_is_triage_not_authority_to_optimize(FeedbackCategory category, HarnessRoute expected)
    {
        await using var store = await Session(); using var f = Feedback(); await Negative(f, category: category);
        var bomb = new Plan((_, _) => throw new Exception("Must not optimize from rating alone"));
        var item = Assert.Single((await new AutoHarnessIntake(Queue, new ConservativeHarnessDiagnoser(), bomb, bomb).ProcessAsync(store, f, Policy)).Items);
        Assert.Equal(expected, item.Route); Assert.Equal(HarnessIntakeOutcome.Routed, item.Outcome);
    }

    [Theory]
    [InlineData(true, true, "Succeeded", false, HarnessRoute.Reconcile)]
    [InlineData(false, false, "Succeeded", false, HarnessRoute.Investigate)]
    [InlineData(true, false, "TimedOut", true, HarnessRoute.Reconcile)]
    [InlineData(true, false, "OutcomeUnknown", false, HarnessRoute.Reconcile)]
    public async Task Incomplete_or_unknown_effects_veto_diagnosis_and_planning(bool terminal, bool pending, string outcome, bool effects, HarnessRoute expected)
    {
        await using var store = await Session(terminal, pending, outcome, effects); using var f = Feedback(); await Negative(f);
        var diagnose = new Diagnose(_ => throw new Exception("Do not diagnose incomplete evidence"));
        var item = Assert.Single((await new AutoHarnessIntake(Queue, diagnose, Planner(HarnessAssetKind.Skill)).ProcessAsync(store, f, Policy)).Items);
        Assert.Equal(expected, item.Route); Assert.NotEqual(HarnessIntakeOutcome.ReviewReady, item.Outcome);
        Assert.False(File.Exists(Path.Combine(item.Directory, "proposal.json")));
    }

    [Fact]
    public async Task Evidence_contains_the_rated_turn_and_not_later_turns()
    {
        await using var store = await Session(outcome: "Failed");
        await store.CommitAsync(new(0, StoreRecordKind.UserInput, J(new { text = "Private unrelated next task" })));
        await store.CommitAsync(new(0, StoreRecordKind.ModelResponse, J(new { text = "Next response" })));
        using var f = Feedback(); await Negative(f);
        var d = new Diagnose(e =>
        {
            Assert.Equal(5, e.Records.Count);
            Assert.Contains(e.Records, r => r.Kind == StoreRecordKind.ToolCallCompleted);
            Assert.DoesNotContain("Private unrelated", JsonSerializer.Serialize(e));
            return new(HarnessRoute.Investigate, "Read the actual check failure", [4]);
        });
        Assert.Equal(HarnessIntakeOutcome.Routed, Assert.Single((await new AutoHarnessIntake(Queue, d).ProcessAsync(store, f, Policy)).Items).Outcome);
    }

    [Fact]
    public async Task Duplicate_feedback_is_not_replanned_after_store_reopen()
    {
        await using var store = await Session(); using var f = Feedback(); await Negative(f);
        int calls = 0;
        var planner = new Plan((_, _) => { calls++; return Task.FromResult(new HarnessChangeProposal("Fix", [2], [new(HarnessAssetKind.SystemPrompt, "prompt", "new")])); });
        await new AutoHarnessIntake(Queue, Route(HarnessRoute.Application), planner).ProcessAsync(store, f, Policy);
        var second = await new AutoHarnessIntake(Queue, Route(HarnessRoute.Application), planner).ProcessAsync(store, f, Policy);
        Assert.Equal(1, calls); Assert.Equal(HarnessIntakeOutcome.AlreadyProcessed, Assert.Single(second.Items).Outcome);
        var old = Assert.Single((await f.ListAsync()).Items);
        await f.PutAsync(new(2, FeedbackRating.Negative, "A changed observation", IfVersion: old.Version));
        await new AutoHarnessIntake(Queue, Route(HarnessRoute.Application), planner).ProcessAsync(store, f, Policy);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Concurrent_intakes_only_plan_once()
    {
        await using var store = await Session(); using var f = Feedback(); await Negative(f);
        int calls = 0;
        var planner = new Plan(async (_, _) => { Interlocked.Increment(ref calls); await Task.Delay(30); return new("Fix", [2], [new(HarnessAssetKind.ToolPolicy, "tools", "new")]); });
        var one = new AutoHarnessIntake(Queue, Route(HarnessRoute.Application), planner);
        var two = new AutoHarnessIntake(Queue, Route(HarnessRoute.Application), planner);
        var results = await Task.WhenAll(one.ProcessAsync(store, f, Policy), two.ProcessAsync(store, f, Policy));
        Assert.Equal(1, calls);
        Assert.Single(results.SelectMany(r => r.Items), i => i.Outcome == HarnessIntakeOutcome.ReviewReady);
    }

    [Theory]
    [InlineData(HarnessRoute.Application, HarnessAssetKind.SdkPatch)]
    [InlineData(HarnessRoute.Sdk, HarnessAssetKind.SystemPrompt)]
    public async Task Mixed_lane_proposals_are_rejected(HarnessRoute route, HarnessAssetKind kind)
    {
        await using var store = await Session(); using var f = Feedback(); await Negative(f);
        var planner = Planner(kind);
        var item = Assert.Single((await new AutoHarnessIntake(Queue, Route(route), planner, planner).ProcessAsync(store, f, Policy)).Items);
        Assert.Equal(HarnessIntakeOutcome.Failed, item.Outcome);
        Assert.False(File.Exists(Path.Combine(item.Directory, "proposal.json")));
    }

    [Fact]
    public async Task Made_up_evidence_references_are_rejected_before_planning()
    {
        await using var store = await Session(); using var f = Feedback(); await Negative(f);
        var d = new Diagnose(_ => new(HarnessRoute.Sdk, "Unsupported assertion", [999]));
        Assert.Equal(HarnessIntakeOutcome.Failed, Assert.Single((await new AutoHarnessIntake(Queue, d).ProcessAsync(store, f, Policy)).Items).Outcome);
    }

    [Fact]
    public async Task Missing_feedback_target_is_deferred_without_inventing_context()
    {
        await using var store = await Session(); using var f = Feedback(); await Negative(f, 99);
        var d = new Diagnose(_ => throw new Exception("No evidence"));
        Assert.Equal(HarnessIntakeOutcome.Deferred, Assert.Single((await new AutoHarnessIntake(Queue, d).ProcessAsync(store, f, Policy)).Items).Outcome);
    }

    [Fact]
    public async Task Truncated_feedback_and_evidence_budget_block_all_planning()
    {
        await using var store = await Session(); using var f = Feedback(); await Negative(f);
        await File.AppendAllTextAsync(f.FilePath, "broken record\n");
        var intake = new AutoHarnessIntake(Queue, new Diagnose(_ => throw new Exception("Must not diagnose")));
        var truncated = await intake.ProcessAsync(store, f, Policy);
        Assert.False(truncated.Complete); Assert.Empty(truncated.Items);
        using var valid = Feedback(); await Negative(valid);
        var budget = await intake.ProcessAsync(store, valid, Policy with { MaximumRecords = 1 });
        Assert.False(budget.Complete); Assert.Empty(budget.Items);
    }

    [Fact]
    public async Task A_callback_ignoring_cancellation_cannot_keep_intake_waiting()
    {
        await using var store = await Session(); using var f = Feedback(); await Negative(f);
        var never = new TaskCompletionSource<HarnessChangeProposal>();
        var item = Assert.Single((await new AutoHarnessIntake(Queue, Route(HarnessRoute.Application), new Plan((_, _) => never.Task))
            .ProcessAsync(store, f, Policy with { Timeout = TimeSpan.FromMilliseconds(100) })).Items);
        Assert.Equal(HarnessIntakeOutcome.Cancelled, item.Outcome);
        var second = await new AutoHarnessIntake(Queue, Route(HarnessRoute.Application)).ProcessAsync(store, f, Policy);
        Assert.Equal(HarnessIntakeOutcome.AlreadyProcessed, Assert.Single(second.Items).Outcome);
    }

    [Fact]
    public async Task Positive_feedback_does_not_invoke_diagnosis()
    {
        await using var store = await Session(); using var f = Feedback();
        await f.PutAsync(new(2, FeedbackRating.Positive));
        var r = await new AutoHarnessIntake(Queue, new Diagnose(_ => throw new Exception("Positive feedback"))).ProcessAsync(store, f, Policy);
        Assert.True(r.Complete); Assert.Empty(r.Items);
    }

    [Fact]
    public async Task Item_budget_can_advance_past_already_processed_feedback()
    {
        await using var store = await Session(); using var f = Feedback(); await Negative(f);
        await store.CommitAsync(new(0, StoreRecordKind.UserInput, J(new { text = "next" })));
        await store.CommitAsync(new(0, StoreRecordKind.ModelResponse, J(new { text = "next" })));
        await store.CommitAsync(new(0, StoreRecordKind.RunFinished, J(new { outcome = "Completed" })));
        await Negative(f, 5);
        var intake = new AutoHarnessIntake(Queue, new ConservativeHarnessDiagnoser());
        var first = await intake.ProcessAsync(store, f, Policy with { MaximumFeedbackItems = 1 });
        Assert.False(first.Complete);
        var second = await intake.ProcessAsync(store, f, Policy with { MaximumFeedbackItems = 1 });
        Assert.True(second.Complete);
        Assert.Equal(2, second.Items.Count);
        Assert.Contains(second.Items, x => x.Outcome == HarnessIntakeOutcome.AlreadyProcessed);
        Assert.Contains(second.Items, x => x.Outcome == HarnessIntakeOutcome.Routed);
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
