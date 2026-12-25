using System.Text.Json;
using Dougong.Agent;
using Dougong.Evolution;

namespace Dougong.Evolution.Tests;

public sealed class AutoHarnessGapTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "auto-harness-gap-" + Guid.NewGuid().ToString("N"));
    private static JsonElement J(object value) => JsonSerializer.SerializeToElement(value);
    private static AutoHarnessPolicy Policy => new("gap-policy-v1");

    public void Dispose() => OwnedTestDirectory.Delete(_root);

    [Fact]
    public async Task Scheduler_RunAsync_observes_process_passes_until_cancelled()
    {
        var session = await Session("sched-run", failTool: true);
        await using (session.Store) using (session.Feedback)
        {
            var scheduler = new AutoHarnessScheduler(Path.Combine(_root, "sched-run"), new EvidenceHarnessDiagnoser());
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var observed = 0;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scheduler.RunAsync(
                _ => Task.FromResult<IReadOnlyList<AutoHarnessSessionSource>>([new(session.Store, session.Feedback)]),
                Policy,
                TimeSpan.FromMilliseconds(40),
                result =>
                {
                    observed++;
                    Assert.True(result.Complete);
                    if (observed >= 2) cts.Cancel();
                },
                cts.Token));
            Assert.True(observed >= 1);
            Assert.True(File.Exists(Path.Combine(_root, "sched-run", "stats.json")));
        }
    }

    private async Task<(JsonlAgentStore Store, JsonlMessageFeedbackStore Feedback)> Session(string id, bool failTool = false, string? note = null)
    {
        Directory.CreateDirectory(_root);
        var store = await JsonlAgentStore.OpenAsync(Path.Combine(_root, id + ".jsonl"), id);
        await store.CommitAsync(new(0, StoreRecordKind.UserInput, J("Repair the failing check")));
        await store.CommitAsync(new(0, StoreRecordKind.ModelResponse, J(new { text = "Done" })));
        if (failTool)
        {
            await store.CommitAsync(new(0, StoreRecordKind.ToolCallStarted, J(new { id = "call", tool = "check", mayHaveIrreversibleEffects = false })));
            await store.CommitAsync(new(0, StoreRecordKind.ToolCallCompleted, J(new { id = "call", tool = "check", outcome = "Failed", content = "CS1002 build failed; token sk-secretvalue99" })));
        }
        await store.CommitAsync(new(0, StoreRecordKind.RunFinished, J(new { outcome = "Completed" })));
        var feedback = new JsonlMessageFeedbackStore(Path.Combine(_root, id + ".feedback"));
        await feedback.PutAsync(new(2, FeedbackRating.Negative, note ?? "Host check did not run", FeedbackCategory.TaskResult));
        return (store, feedback);
    }

    [Fact]
    public void Redaction_removes_secrets_and_emails_without_changing_ordinary_text()
    {
        Assert.Equal("keep this", HarnessEvidenceRedaction.Redact("keep this"));
        var redacted = HarnessEvidenceRedaction.Redact("mail a@example.com key sk-secretvalue99 password=hunter2");
        Assert.DoesNotContain("a@example.com", redacted);
        Assert.DoesNotContain("sk-secretvalue99", redacted);
        Assert.DoesNotContain("hunter2", redacted);
        Assert.Contains("[redacted]", redacted);
    }

    [Fact]
    public async Task Evidence_diagnoser_routes_build_faults_to_sdk_without_claiming_proof()
    {
        var (store, feedback) = await Session("sdk", failTool: true);
        await using (store) using (feedback)
        {
            var records = new List<StoreRecord>();
            await foreach (var record in store.ReadCommittedAsync()) records.Add(record);
            var item = (await feedback.ListAsync()).Items.Single();
            var evidence = new HarnessEvidence(store.SessionId, item, records, true, false, []);
            var diagnosis = await new EvidenceHarnessDiagnoser().DiagnoseAsync(evidence, CancellationToken.None);
            Assert.Equal(HarnessRoute.Sdk, diagnosis.Route);
            Assert.Contains("not a proven SDK root cause", diagnosis.Reason);
            Assert.Contains(diagnosis.EvidenceSequences, s => records.Any(r => r.Sequence == s && r.Kind == StoreRecordKind.ToolCallCompleted));
        }
    }

    [Fact]
    public async Task Conservative_diagnoser_still_refuses_to_select_an_optimizer()
    {
        var (store, feedback) = await Session("triage", failTool: true);
        await using (store) using (feedback)
        {
            var item = Assert.Single((await new AutoHarnessIntake(Path.Combine(_root, "queue"), new ConservativeHarnessDiagnoser())
                .ProcessAsync(store, feedback, Policy)).Items);
            Assert.Equal(HarnessIntakeOutcome.Routed, item.Outcome);
            Assert.Equal(HarnessRoute.Investigate, item.Route);
        }
    }

    [Fact]
    public async Task Task_factory_uses_the_committed_user_input_and_skips_incomplete_turns()
    {
        var (store, feedback) = await Session("task");
        await using (store) using (feedback)
        {
            var records = new List<StoreRecord>();
            await foreach (var record in store.ReadCommittedAsync()) records.Add(record);
            var item = (await feedback.ListAsync()).Items.Single();
            var task = HarnessTaskFactory.FromEvidence(new HarnessEvidence(store.SessionId, item, records, true, false, []));
            Assert.NotNull(task);
            Assert.Equal("Repair the failing check", task!.Prompt);
            Assert.Null(HarnessTaskFactory.FromEvidence(new HarnessEvidence(store.SessionId, item, records, false, false, ["missing"])));
        }
    }

    [Fact]
    public async Task Aggregator_clusters_the_same_tool_failure_across_sessions()
    {
        var queue = Path.Combine(_root, "queue");
        var first = await Session("one", failTool: true);
        var second = await Session("two", failTool: true);
        await using (first.Store) using (first.Feedback) await using (second.Store) using (second.Feedback)
        {
            var intake = new AutoHarnessIntake(queue, new EvidenceHarnessDiagnoser());
            await intake.ProcessAsync(first.Store, first.Feedback, Policy);
            await intake.ProcessAsync(second.Store, second.Feedback, Policy);
            var report = await new AutoHarnessAggregator(queue).AggregateAsync();
            Assert.Equal(2, report.Sessions);
            var cluster = Assert.Single(report.Clusters);
            Assert.Equal(2, cluster.Sessions);
            Assert.Equal(HarnessRoute.Sdk, cluster.Route);
            Assert.StartsWith("tool:", cluster.Signal);
        }
    }

    [Fact]
    public async Task Scheduler_records_stats_and_does_not_activate()
    {
        var first = await Session("sched-a", failTool: true);
        var second = await Session("sched-b", failTool: true);
        await using (first.Store) using (first.Feedback) await using (second.Store) using (second.Feedback)
        {
            var scheduler = new AutoHarnessScheduler(Path.Combine(_root, "sched"), new EvidenceHarnessDiagnoser());
            var result = await scheduler.ProcessAsync(
                [new(first.Store, first.Feedback), new(second.Store, second.Feedback)], Policy);
            Assert.True(result.Complete);
            Assert.Equal(2, result.Sessions.Count);
            Assert.Single(result.Aggregates.Clusters);
            Assert.Equal(1, result.Stats.Runs);
            Assert.True(File.Exists(Path.Combine(_root, "sched", "stats.json")));
            var again = await scheduler.ProcessAsync(
                [new(first.Store, first.Feedback), new(second.Store, second.Feedback)], Policy);
            Assert.Equal(2, again.Stats.Runs);
            Assert.All(again.Sessions.SelectMany(s => s.Items), i => Assert.Equal(HarnessIntakeOutcome.AlreadyProcessed, i.Outcome));
        }
    }

    [Fact]
    public async Task Redacted_evidence_keeps_record_identity()
    {
        var (store, feedback) = await Session("redact", failTool: true, note: "contact ops@example.com");
        await using (store) using (feedback)
        {
            var records = new List<StoreRecord>();
            await foreach (var record in store.ReadCommittedAsync()) records.Add(record);
            var item = (await feedback.ListAsync()).Items.Single();
            var redacted = HarnessEvidenceRedaction.Redact(new HarnessEvidence(store.SessionId, item, records, true, false, []));
            Assert.Equal(records.Select(r => r.Sequence), redacted.Records.Select(r => r.Sequence));
            Assert.DoesNotContain("ops@example.com", redacted.Feedback.Note);
            Assert.DoesNotContain("sk-secretvalue99", redacted.Records.Single(r => r.Kind == StoreRecordKind.ToolCallCompleted).Payload.GetRawText());
        }
    }
}
