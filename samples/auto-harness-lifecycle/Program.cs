using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Dougong.Agent;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
var root = args.Length == 2 && args[0] == "--output" ? Path.GetFullPath(args[1]) : Path.Combine(Path.GetTempPath(), "harness-lifecycle-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var bundles = new HarnessBundleStore(Path.Combine(root, "bundles"));
var original = new HarnessBundle("assistant", [
    new(HarnessAssetKind.SystemPrompt, "main", "Complete the task."),
    new(HarnessAssetKind.ContextPolicy, "context", JsonSerializer.Serialize(new HarnessContextPolicy(32000, 512))),
    new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy(["verify"]))),
    new(HarnessAssetKind.CompletionCheck, "completion", JsonSerializer.Serialize(new HarnessCompletionPolicy(["task"]))),
]);
var first = await bundles.ImportAsync(original);
await bundles.ActivateAsync(first, 0, "Initial integration fixture bundle");
var oldSession = await bundles.BindSessionAsync("old-session", "assistant");
var evaluator = new DomainEvaluator(Path.Combine(root, "trials"));
var before = await evaluator.EvaluateAsync(new("bootstrap", "bootstrap", new("feedback-task", "Complete with a verified receipt"), first, original), default);
if (before.Passed) throw new InvalidOperationException("Fixture must exhibit missing completion evidence.");
var initialLog = Path.Combine(root, "trials/bootstrap/agent.jsonl");
await using var feedbackSession = await JsonlAgentStore.OpenAsync(initialLog, "bootstrap");
long message = 0;
await foreach (var record in feedbackSession.ReadCommittedAsync()) if (record.Kind == StoreRecordKind.ModelResponse) message = record.Sequence;
using var feedback = new JsonlMessageFeedbackStore(JsonlMessageFeedbackStore.PathFor(initialLog));
await feedback.PutAsync(new(message, FeedbackRating.Negative, "Fixture: completion lacks a verification receipt", FeedbackCategory.TaskResult));
var intake = new AutoHarnessIntake(Path.Combine(root, "intake"), new Diagnose(), new Plan());
var item = (await intake.ProcessAsync(feedbackSession, feedback, new("lifecycle-fixture-v1"))).Items.Single();
var evidence = JsonSerializer.Deserialize<HarnessEvidence>(await File.ReadAllTextAsync(Path.Combine(item.Directory, "evidence.json")), json)!;
var proposal = JsonSerializer.Deserialize<HarnessChangeProposal>(await File.ReadAllTextAsync(Path.Combine(item.Directory, "proposal.json")), json)!;
var optimizer = new ApplicationProposalOptimizer(evidence, proposal);
var evolution = await new HarnessEvolutionEngine(bundles, optimizer, evaluator).RunAsync(new("assistant", "fixture-holdout-v1", "completion-receipt-v1",
    [new("d1", "Complete development task one"), new("d2", "Complete development task two")],
    [new("v1", "Complete independent fixture task one"), new("v2", "Complete independent fixture task two")])
{
    MaximumRounds = 1, Repeats = 1,
    // This fixture adds a real tool round. The permitted tradeoff is declared before evaluation.
    Gates = new() { MaximumTokenRatio = 2.5m, MaximumCostRatio = 1, MaximumDurationRatio = 1000 },
});
if (evolution.Outcome != HarnessEvolutionOutcome.Promoted) throw new InvalidOperationException("Bundle evolution failed: " + evolution.Reason);
var next = await bundles.BindSessionAsync("new-session", "assistant");
var oldCheck = await evaluator.Execute(oldSession, Path.Combine(root, "old-after-promotion"), "old remains old", default);
var newCheck = await evaluator.Execute(next, Path.Combine(root, "new-after-promotion"), "new uses bundle", default);
if (oldCheck.Accepted || !newCheck.Accepted) throw new InvalidOperationException("Actual runtime/completion policy did not follow pinned sessions.");
await bundles.RollbackAsync("assistant", 2, "Fixture demonstrates whole-bundle rollback");
if ((await bundles.BindSessionAsync("new-session", "assistant")).Binding.Version != next.Binding.Version) throw new InvalidOperationException("Rollback changed an existing session.");
var sdk = await SdkFixture.Run(Path.Combine(root, "sdk"), json);
var receipt = new { Fixture = "deterministic model seams and real Agent/checks/repository processes", RemoteModelCalls = 0,
    FeedbackToNonSkillBundle = "PASS", Evolution = evolution, OldSessionStillOriginal = !oldCheck.Accepted,
    NewSessionAccepted = newCheck.Accepted, RollbackRevision = (await bundles.GetActiveAsync("assistant"))!.Revision,
    ExistingNewSessionPinned = true, SdkValidation = sdk,
    QualityClaim = "Integration and gate evidence only; not production quality/generalization evidence.", Directory = root };
await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(receipt, json));
Console.WriteLine(JsonSerializer.Serialize(receipt, json));

sealed class Diagnose : IHarnessDiagnoser
{
    public Task<HarnessDiagnosis> DiagnoseAsync(HarnessEvidence e, CancellationToken ct) => Task.FromResult(new HarnessDiagnosis(HarnessRoute.Application,
        "Fixture host check failed because completion had no executed verification receipt.", [e.Feedback.RecordSequence]));
}
sealed class Plan : IHarnessChangePlanner
{
    public Task<HarnessChangeProposal> ProposeAsync(HarnessEvidence e, HarnessDiagnosis d, CancellationToken ct) => Task.FromResult(new HarnessChangeProposal(
        "Require a real verification tool call before completion.", d.EvidenceSequences,
        [new(HarnessAssetKind.SystemPrompt, "main", "[verified-completion] Run verify before claiming completion.")]));
}
sealed class DomainEvaluator(string root) : IHarnessBundleEvaluator
{
    public async Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest r, CancellationToken ct)
    {
        var dir = Path.Combine(root, r.TrialId); var store = new HarnessBundleStore(Path.Combine(dir, "bundle"));
        var version = await store.ImportAsync(r.Bundle, ct);
        if (version != r.Version) throw new InvalidDataException("Trial bundle identity changed.");
        await store.ActivateAsync(version, 0, "Trial-only selection", ct);
        var session = await store.BindSessionAsync(r.TrialId, version.Name, ct);
        var result = await Execute(session, dir, r.Task.Prompt, ct);
        return new(true, result.Accepted, [new("task", result.Accepted, result.Evidence)],
            new(result.Accepted ? 1 : 0, result.Seconds, new(result.Tokens, 0, "USD")), "Host receipt check: " + result.Accepted, result.Evidence);
    }
    internal async Task<(bool Accepted, decimal Seconds, long Tokens, string Evidence)> Execute(PinnedHarnessSession session, string dir, string task, CancellationToken ct)
    {
        Directory.CreateDirectory(dir); var tool = new Verify(); using var client = new WorkflowClient();
        await using var log = await JsonlAgentStore.OpenAsync(Path.Combine(dir, "agent.jsonl"), session.Binding.SessionId, ct);
        var runtime = session.CreateRuntime(client, [tool], new Approver(), log);
        var clock = Stopwatch.StartNew(); AgentRunOutcome native = AgentRunOutcome.Failed;
        await foreach (var evt in runtime.RunAsync(new(session.Binding.SessionId, "task", [], task, 3), ct))
            if (evt is AgentEvent.RunFinished f) native = f.Outcome;
        var path = Path.Combine(dir, "host-check.json");
        var accepted = session.AcceptCompletion(native, [new("task", tool.Calls == 1, path)]);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { native, tool.Calls, accepted, Version = session.Binding.Version }), ct);
        return (accepted, (decimal)clock.Elapsed.TotalSeconds, client.Calls * 30L, path);
    }
    private sealed class Verify : IAgentTool
    {
        internal int Calls;
        public ToolDescriptor Descriptor { get; } = new("verify", "verify", "1", "Emit a fixture verification receipt", JsonSerializer.SerializeToElement(new { type = "object", properties = new { }, additionalProperties = false }));
        public ToolPermission DescribePermission(JsonElement args) => new(ToolAccess.None, true, [], [], []);
        public ToolExecutionPlan DescribeExecution(JsonElement args) => ToolExecutionPlan.Serial;
        public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation i, CancellationToken ct) { Calls++; return ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new { checkedTask = true }))); }
    }
    private sealed class Approver : IToolApprover
    { public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest r, CancellationToken ct = default) => ValueTask.FromResult(ToolApprovalDecision.Allow("Only registered local fixture tools")); }
    private sealed class WorkflowClient : IChatClient
    {
        internal int Calls;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask; Calls++;
            if (Calls == 1 && messages.Any(m => m.Text.Contains("[verified-completion]", StringComparison.Ordinal)))
                yield return new(ChatRole.Assistant, [new FunctionCallContent("verification", "verify", new Dictionary<string, object?>())]);
            else yield return new(ChatRole.Assistant, "Completed");
            yield return new(ChatRole.Assistant, [new UsageContent(new UsageDetails { InputTokenCount = 20, OutputTokenCount = 10 })]);
        }
        public object? GetService(Type type, object? key = null) => null;
        public void Dispose() { }
    }
}
