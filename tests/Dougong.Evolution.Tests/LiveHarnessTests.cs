using System.Runtime.CompilerServices;
using System.Text.Json;
using Dougong.Agent;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Tests;

public sealed class LiveHarnessTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "live-harness-tests-" + Guid.NewGuid().ToString("N"));
    private static HarnessBundle Bundle(string method) => new("live", [
        new(HarnessAssetKind.SystemPrompt, "method", method),
        new(HarnessAssetKind.ContextPolicy, "context", JsonSerializer.Serialize(new HarnessContextPolicy(128000, 8192))),
        new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy([]))),
        new(HarnessAssetKind.CompletionCheck, "completion", JsonSerializer.Serialize(new HarnessCompletionPolicy(["task"])))]);
    private sealed class Sink(bool fail = false) : IHarnessLiveObservationSink
    {
        internal readonly List<HarnessLiveObservation> Items = [];
        public Task RecordAsync(HarnessLiveObservation observation, CancellationToken ct)
        { if (fail) throw new IOException("storage"); lock (Items) Items.Add(observation); return Task.CompletedTask; }
    }
    private sealed class Client : IChatClient
    {
        internal ChatOptions? Received;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Received = options; await Task.Yield();
            yield return new(ChatRole.Assistant, "PRIVATE CONTENT never captured");
            yield return new(ChatRole.Assistant, [new UsageContent(new() { InputTokenCount = 100, OutputTokenCount = 10, TotalTokenCount = 110 })])
                { FinishReason = ChatFinishReason.Length, ModelId = "fixed-model" };
        }
        public object? GetService(Type type, object? key = null) => null;
    public void Dispose() { }
    }
    private sealed class Runtime(IChatClient client, ChatOptions options) : IAgentRuntime
    {
        public async IAsyncEnumerable<AgentEvent> RunAsync(AgentRunRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new AgentEvent.RunStarted(request.SessionId, request.TurnId);
            await foreach (var update in client.GetStreamingResponseAsync([new(ChatRole.User, request.UserInput)], options, cancellationToken))
                if (update.Text.Length > 0) yield return new AgentEvent.TextDelta(update.Text);
            yield return new AgentEvent.RunFinished(AgentRunOutcome.Completed);
        }
    }
    [Fact]
    public async Task Passive_capture_preserves_options_events_and_concurrent_session_attribution_without_storing_text()
    {
        var sink = new Sink(); var capture = new HarnessLiveCapture(sink, "config", TimeSpan.FromHours(1));
        var client = new Client(); var options = new ChatOptions { MaxOutputTokens = 8192, Temperature = .2f };
        var runtime = capture.WrapRuntime(new Runtime(capture.WrapClient(client), options));
        async Task Run(string id)
        {
            var events = new List<AgentEvent>(); await foreach (var e in runtime.RunAsync(new(id, "turn", [], "PRIVATE REQUEST"))) events.Add(e);
            Assert.Equal(3, events.Count); Assert.Equal(AgentRunOutcome.Completed, Assert.IsType<AgentEvent.RunFinished>(events[^1]).Outcome);
        }
        await Task.WhenAll(Run("one"), Run("two"));
        Assert.Same(options, client.Received); Assert.Equal(2, sink.Items.Count);
        Assert.Equal(new[] { "one", "two" }, sink.Items.Select(i => i.SessionId).Order().ToArray());
        foreach (var item in sink.Items)
        {
            Assert.True(item.EnumerationCompleted); Assert.Equal("length", Assert.Single(item.ModelRequests).FinishReason);
            Assert.Equal(110, item.ModelRequests[0].TotalTokens); Assert.Equal(8192, item.ModelRequests[0].MaximumOutputTokens);
        }
        Assert.DoesNotContain("PRIVATE", JsonSerializer.Serialize(sink.Items));
    }
    [Fact]
    public async Task Failed_capture_does_not_change_a_real_turn_outcome()
    {
        var errors = new List<string>(); var capture = new HarnessLiveCapture(new Sink(true), "config", TimeSpan.Zero, errors.Add);
        using var client = new Client();
        var runtime = capture.WrapRuntime(new Runtime(capture.WrapClient(client), new()));
        AgentRunOutcome? outcome = null;
        await foreach (var item in runtime.RunAsync(new("one", "turn", [], "input"))) if (item is AgentEvent.RunFinished f) outcome = f.Outcome;
        Assert.Equal(AgentRunOutcome.Completed, outcome); Assert.Single(errors);
    }
    private sealed class Approver : IToolApprover
    {
        public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest request, CancellationToken ct = default)
            => ValueTask.FromResult(ToolApprovalDecision.Allow("test"));
    }
    [Fact]
    public async Task Actual_agent_loop_captures_length_without_fabricating_a_durable_submission()
    {
        var sink = new Sink(); var capture = new HarnessLiveCapture(sink, "config", TimeSpan.FromHours(1));
        using var client = new Client();
        var runtime = capture.WrapRuntime(new LoopAgentRuntime(capture.WrapClient(client), new ToolDispatcher(new Approver())));
        AgentRunOutcome? outcome = null;
        await foreach (var evt in runtime.RunAsync(new("real-loop", "turn", [], "input"))) if (evt is AgentEvent.RunFinished f) outcome = f.Outcome;
        Assert.Equal(AgentRunOutcome.Completed, outcome);
        var item = Assert.Single(sink.Items); Assert.Equal("length", Assert.Single(item.ModelRequests).FinishReason);
        Assert.DoesNotContain("submitted", JsonSerializer.Serialize(item), StringComparison.OrdinalIgnoreCase);
    }
    [Fact]
    public async Task Abandoned_enumeration_preserves_a_provisional_checkpoint_but_never_a_completed_sample()
    {
        var capture = new HarnessLiveCapture(new FileHarnessLiveObservationSink(_root), "config", TimeSpan.FromHours(1));
        using var client = new Client();
        var runtime = capture.WrapRuntime(new LoopAgentRuntime(capture.WrapClient(client), new ToolDispatcher(new Approver())));
        await foreach (var evt in runtime.RunAsync(new("abandoned", "turn", [], "input"))) if (evt is AgentEvent.TextDelta) break;
        var partial = Assert.Single(Directory.GetFiles(Path.Combine(_root, "progress"), "*.json", SearchOption.AllDirectories));
        var item = JsonSerializer.Deserialize<HarnessLiveObservation>(await File.ReadAllTextAsync(partial), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.False(item.EnumerationCompleted); Assert.False(Assert.Single(item.ModelRequests).StreamCompleted);
        Assert.False(Directory.Exists(Path.Combine(_root, "observations")));
    }
    private sealed class Verifier : IHarnessLiveSampleVerifier
    {
        internal readonly System.Collections.Concurrent.ConcurrentDictionary<string, HarnessLiveSample> Samples = new();
        public Task<HarnessLiveSample?> VerifyAsync(HarnessLiveObservation observation, CancellationToken ct)
            => Task.FromResult(Samples.GetValueOrDefault(observation.Id));
    }
    private sealed class Evaluator : IHarnessBundleEvaluator
    {
        internal int Calls;
        public Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest request, CancellationToken ct)
        {
            Calls++; var pass = request.Bundle.Assets.Any(a => a.Content == "candidate") || request.Task.Id.EndsWith("01", StringComparison.Ordinal);
            return Task.FromResult(new HarnessTaskEvaluation(true, pass, [new("task", pass, request.TrialId)],
                new(pass ? 1 : 0, 100, new(100, null, "PLAN")), "mechanism fixture, not real quality evidence", request.TrialId));
        }
    }
    private async Task<(HarnessLiveCampaignPolicy Policy, HarnessBundleStore Store)> Policy()
    {
        var store = new HarnessBundleStore(Path.Combine(_root, "bundles")); var original = await store.ImportAsync(Bundle("original"));
        await store.ActivateAsync(original, 0, "isolated original");
        return (new("campaign", "config", original, Bundle("candidate"), new Dictionary<string, HarnessSamplePartition>
        { ["dev"] = HarnessSamplePartition.Development, ["val"] = HarnessSamplePartition.Validation }, [])
        { ActorModel = "fixed-model", ActorProtocol = "AnthropicMessages", Gates = new() { MinimumDevelopmentQualityGain = .05m, MaximumDurationRatio = 1.5m, MaximumTokenRatio = 1.25m, RequireCostMetrics = false } }, store);
    }
    private static (HarnessLiveObservation Observation, HarnessLiveSample Sample) Sample(int number, string family, HarnessSamplePartition partition, bool pass)
    {
        var id = number.ToString("D30") + (pass ? "01" : "00");
        // Successful host submission intentionally disposes the iterator before any fabricated native Completed.
        var observation = new HarnessLiveObservation(id, "session-" + number, "turn", "config", pass ? null : AgentRunOutcome.Completed, !pass, false, 100,
            [new(1, pass ? "stop" : "length", true, 90, 10, 100, id, 100) { ModelId = "fixed-model", Protocol = "AnthropicMessages", MaximumOutputTokens = 8192 }]);
        var sample = new HarnessLiveSample(id, family, partition, new(true, !pass, pass, "source-" + number, 3, 12, 0, 100, 10),
            new(true, pass, [new("task", pass, id)], new(pass ? 1 : 0, 100, new(100, null, "PLAN")), "fixture", id), true, "evidence-" + number);
        return (observation, sample);
    }
    [Fact]
    public async Task Sufficient_verified_samples_freeze_then_pair_validate_activate_and_retry_delivery_without_task_replay()
    {
        var (policy, store) = await Policy(); var verifier = new Verifier(); var evaluator = new Evaluator(); int deliveries = 0;
        var pipeline = new MeasuredLiveHarnessPipeline(store, policy, evaluator, (r, ct) =>
        {
            if (++deliveries == 1) throw new IOException("delivery interrupted");
            return Task.FromResult<HarnessDeliveryReceipt?>(new("fixture", _root, r.Candidate!.ContentHash));
        }, Path.Combine(_root, "pipeline"));
        var campaign = new HarnessLiveCampaign(_root, policy, verifier, pipeline);
        var samples = new[] { Sample(1, "dev", HarnessSamplePartition.Development, false), Sample(2, "dev", HarnessSamplePartition.Development, true),
            Sample(3, "val", HarnessSamplePartition.Validation, false), Sample(4, "val", HarnessSamplePartition.Validation, true) };
        foreach (var item in samples) { verifier.Samples.TryAdd(item.Observation.Id, item.Sample); await campaign.RecordAsync(item.Observation, default); }
        Assert.Equal(0, evaluator.Calls); // capture never blocks on evaluation
        Assert.Equal("ReadyForEvaluation", (await campaign.PrepareAsync()).Stage);
        var frozen = await File.ReadAllBytesAsync(Path.Combine(_root, "campaign", "frozen.json"));
        var pending = await campaign.AdvanceAsync();
        Assert.Equal("DeliveryPending", pending.Stage); Assert.Equal(8, evaluator.Calls);
        var journal = await store.ReadRunJournalAsync(pending.Evaluation!.RunId);
        Assert.Equal("finished", journal.GetProperty("stage").GetString());
        Assert.Equal(1, (await store.GetActiveAsync("live"))!.Revision); // delivery must finish before activation
        Assert.Equal("Promoted", (await campaign.AdvanceAsync()).Stage); Assert.Equal(8, evaluator.Calls); Assert.Equal(2, deliveries);
        Assert.Equal(2, (await store.GetActiveAsync("live"))!.Revision);
        Assert.Equal(frozen, await File.ReadAllBytesAsync(Path.Combine(_root, "campaign", "frozen.json")));
        Assert.Equal("Promoted", (await campaign.AdvanceAsync()).Stage); Assert.Equal(8, evaluator.Calls);
    }
    private sealed class NeverPipeline : IHarnessLiveEvaluationPipeline
    {
        internal int Calls;
        public Task<HarnessLivePipelineResult> RunAsync(HarnessFrozenLiveSet samples, CancellationToken ct)
        { Calls++; throw new IOException("interrupted evaluation"); }
    }
    [Fact]
    public async Task Different_model_and_reduced_output_limits_cannot_manufacture_eligible_failures()
    {
        var (policy, _) = await Policy(); var verifier = new Verifier(); var pipeline = new NeverPipeline();
        var campaign = new HarnessLiveCampaign(_root, policy, verifier, pipeline);
        var dev = Sample(1, "dev", HarnessSamplePartition.Development, false);
        var validation = Sample(3, "val", HarnessSamplePartition.Validation, false);
        var wrongModel = dev.Observation with { ModelRequests = [dev.Observation.ModelRequests[0] with { ModelId = "different-model" }] };
        var reduced = validation.Observation with { ModelRequests = [validation.Observation.ModelRequests[0] with { FinishReason = "tool_calls" },
            validation.Observation.ModelRequests[0] with { Request = 2, MaximumOutputTokens = 256 }] };
        verifier.Samples[dev.Observation.Id] = dev.Sample; verifier.Samples[validation.Observation.Id] = validation.Sample;
        await campaign.RecordAsync(wrongModel, default); await campaign.RecordAsync(reduced, default);
        foreach (var item in new[] { Sample(2, "dev", HarnessSamplePartition.Development, true), Sample(4, "val", HarnessSamplePartition.Validation, true) })
        { verifier.Samples[item.Observation.Id] = item.Sample; await campaign.RecordAsync(item.Observation, default); }
        Assert.Equal("WaitingForIndependentSamples", (await campaign.AdvanceAsync()).Stage); Assert.Equal(0, pipeline.Calls);
        foreach (var item in new[] { Sample(5, "dev", HarnessSamplePartition.Development, false), Sample(6, "val", HarnessSamplePartition.Validation, false) })
        { verifier.Samples[item.Observation.Id] = item.Sample; await campaign.RecordAsync(item.Observation, default); }
        Assert.Equal("ReadyForEvaluation", (await campaign.PrepareAsync()).Stage); Assert.Equal(0, pipeline.Calls);
    }
    [Fact]
    public async Task Unverified_or_used_samples_do_not_trigger_and_interrupted_evaluation_is_not_replayed()
    {
        var (policy, _) = await Policy(); var verifier = new Verifier(); var pipeline = new NeverPipeline();
        var campaign = new HarnessLiveCampaign(_root, policy, verifier, pipeline);
        var items = new[] { Sample(1, "dev", HarnessSamplePartition.Development, false), Sample(2, "dev", HarnessSamplePartition.Development, true),
            Sample(3, "val", HarnessSamplePartition.Validation, false), Sample(4, "val", HarnessSamplePartition.Validation, true) };
        foreach (var item in items) await campaign.RecordAsync(item.Observation, default);
        Assert.Equal("WaitingForIndependentSamples", (await campaign.AdvanceAsync()).Stage); Assert.Equal(0, pipeline.Calls);
        foreach (var item in items) verifier.Samples.TryAdd(item.Observation.Id, item.Sample with { UsedForGeneration = true });
        Assert.Equal("WaitingForIndependentSamples", (await campaign.AdvanceAsync()).Stage);
        foreach (var item in items) verifier.Samples[item.Observation.Id] = item.Sample;
        await Assert.ThrowsAsync<IOException>(() => campaign.AdvanceAsync()); Assert.Equal(1, pipeline.Calls);
        Assert.Equal("InterruptedEvaluation", (await campaign.AdvanceAsync()).Stage); Assert.Equal(1, pipeline.Calls);
    }
    [Fact]
    public async Task Host_owned_worker_starts_after_enough_observations_and_stops_after_promotion()
    {
        var (policy, store) = await Policy(); var verifier = new Verifier(); var evaluator = new Evaluator();
        var pipeline = new MeasuredLiveHarnessPipeline(store, policy, evaluator,
            (r, ct) => Task.FromResult<HarnessDeliveryReceipt?>(new("fixture", _root, r.Candidate!.ContentHash)), Path.Combine(_root, "pipeline"));
        var campaign = new HarnessLiveCampaign(_root, policy, verifier, pipeline);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var worker = campaign.RunWorkerAsync(limit.Token);
        foreach (var item in new[] { Sample(1, "dev", HarnessSamplePartition.Development, false), Sample(2, "dev", HarnessSamplePartition.Development, true),
                     Sample(3, "val", HarnessSamplePartition.Validation, false), Sample(4, "val", HarnessSamplePartition.Validation, true) })
        { verifier.Samples[item.Observation.Id] = item.Sample; await campaign.RecordAsync(item.Observation, default); }
        await worker;
        Assert.Equal(8, evaluator.Calls); Assert.Equal("Promoted", (await campaign.AdvanceAsync()).Stage);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Renaming_or_partially_replacing_consumed_validation_evidence_does_not_make_it_fresh(bool partialOverlap)
    {
        var (policy, store) = await Policy(); var verifier = new Verifier(); var evaluator = new Evaluator();
        Task<HarnessDeliveryReceipt?> Deliver(HarnessEvolutionResult r, CancellationToken ct) => Task.FromResult<HarnessDeliveryReceipt?>(new("fixture", _root, r.Candidate!.ContentHash));
        var first = new HarnessLiveCampaign(_root, policy, verifier,
            new MeasuredLiveHarnessPipeline(store, policy, evaluator, Deliver, Path.Combine(_root, "pipeline")));
        var items = new[] { Sample(1, "dev", HarnessSamplePartition.Development, false), Sample(2, "dev", HarnessSamplePartition.Development, true),
            Sample(3, "val", HarnessSamplePartition.Validation, false), Sample(4, "val", HarnessSamplePartition.Validation, true) };
        foreach (var item in items) { verifier.Samples[item.Observation.Id] = item.Sample; await first.RecordAsync(item.Observation, default); }
        Assert.Equal("Promoted", (await first.AdvanceAsync()).Stage); Assert.Equal(8, evaluator.Calls);
        await store.RollbackAsync("live", 2, "test returns to original");
        var renamed = policy with { Id = "renamed-campaign" };
        var second = new HarnessLiveCampaign(_root, renamed, verifier,
            new MeasuredLiveHarnessPipeline(store, renamed, evaluator, Deliver, Path.Combine(_root, "pipeline")));
        if (partialOverlap) items[3] = Sample(5, "val", HarnessSamplePartition.Validation, true);
        foreach (var item in items)
        {
            var id = Guid.NewGuid().ToString("N");
            verifier.Samples[id] = item.Sample with { ObservationId = id };
            await second.RecordAsync(item.Observation with { Id = id }, default);
        }
        Assert.Equal("EvaluationSetAlreadyUsed", (await second.AdvanceAsync()).Stage);
        Assert.Equal(8, evaluator.Calls); Assert.Equal(3, (await store.GetActiveAsync("live"))!.Revision);
    }
    [Fact]
    public async Task Finite_collection_closes_without_evaluation_and_cannot_be_reopened_by_late_samples_or_restart()
    {
        var (policy, store) = await Policy(); var verifier = new Verifier(); var pipeline = new NeverPipeline();
        var campaign = new HarnessLiveCampaign(_root, policy, verifier, pipeline);
        foreach (var item in new[] { Sample(1, "dev", HarnessSamplePartition.Development, true), Sample(2, "val", HarnessSamplePartition.Validation, true) })
        { verifier.Samples[item.Observation.Id] = item.Sample; await campaign.RecordAsync(item.Observation, default); }
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var worker = campaign.RunWorkerAsync(stop.Token);
        Assert.Equal("CollectionClosedInsufficientEvidence", (await campaign.CompleteCollectionAsync("Declared attempts exhausted without target failures")).Stage);
        await worker.WaitAsync(TimeSpan.FromSeconds(5));
        foreach (var item in new[] { Sample(3, "dev", HarnessSamplePartition.Development, false), Sample(4, "val", HarnessSamplePartition.Validation, false) })
        { verifier.Samples[item.Observation.Id] = item.Sample; await campaign.RecordAsync(item.Observation, default); }
        var restarted = new HarnessLiveCampaign(_root, policy, verifier, pipeline);
        Assert.Equal("CollectionClosedInsufficientEvidence", (await restarted.AdvanceAsync()).Stage);
        Assert.Equal("CollectionClosedInsufficientEvidence", (await restarted.PrepareAsync()).Stage);
        Assert.Equal(0, pipeline.Calls); Assert.Equal(1, (await store.GetActiveAsync("live"))!.Revision);
        Assert.False(File.Exists(Path.Combine(_root, policy.Id, "frozen.json")));
    }
    [Fact]
    public async Task Completing_ready_collection_still_requires_measured_gates_and_delivery_before_activation()
    {
        var (policy, store) = await Policy(); var verifier = new Verifier(); var evaluator = new Evaluator();
        var pipeline = new MeasuredLiveHarnessPipeline(store, policy, evaluator,
            (r, ct) => Task.FromResult<HarnessDeliveryReceipt?>(new("fixture", _root, r.Candidate!.ContentHash)), Path.Combine(_root, "pipeline"));
        var campaign = new HarnessLiveCampaign(_root, policy, verifier, pipeline);
        foreach (var item in new[] { Sample(1, "dev", HarnessSamplePartition.Development, false), Sample(2, "dev", HarnessSamplePartition.Development, true),
            Sample(3, "val", HarnessSamplePartition.Validation, false), Sample(4, "val", HarnessSamplePartition.Validation, true) })
        { verifier.Samples[item.Observation.Id] = item.Sample; await campaign.RecordAsync(item.Observation, default); }
        Assert.Equal("Promoted", (await campaign.CompleteCollectionAsync("Declared attempts complete")).Stage);
        Assert.Equal(8, evaluator.Calls); Assert.Equal(2, (await store.GetActiveAsync("live"))!.Revision);
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
