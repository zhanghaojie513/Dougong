using System.Runtime.CompilerServices;
using System.Text.Json;
using Dougong.Agent;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

// Integration fixture: real Agent/store/feedback/intake, deterministic client.
// It demonstrates routing and an inert completion-check proposal, not measured agent improvement.
var root = Path.Combine(Path.GetTempPath(), "dougong-auto-harness-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var sessionPath = Path.Combine(root, "session.jsonl");
await using var session = await JsonlAgentStore.OpenAsync(sessionPath, "auto-harness-example");
using var client = new ExampleClient();
var runtime = new LoopAgentRuntime(client, new ToolDispatcher(), new FixedStoreAccessor(session));
await foreach (var _ in runtime.RunAsync(new("auto-harness-example", "turn-1", [], "Complete the task and retain host check evidence.", 2))) { }
var records = new List<StoreRecord>();
await foreach (var record in session.ReadCommittedAsync()) records.Add(record);
var response = records.Last(r => r.Kind == StoreRecordKind.ModelResponse);
using var feedback = new JsonlMessageFeedbackStore(JsonlMessageFeedbackStore.PathFor(sessionPath));
await feedback.PutAsync(new(response.Sequence, FeedbackRating.Negative,
    "Integration-fixture feedback: completion was asserted without check evidence.", FeedbackCategory.TaskResult));
var intake = new AutoHarnessIntake(Path.Combine(root, "intake"), new CompletionDiagnosis(), new CompletionPlan());
var result = await intake.ProcessAsync(session, feedback, new("example-completion-policy-v1"));
var item = result.Items.Single();
if (item.Outcome != HarnessIntakeOutcome.ReviewReady || item.Route != HarnessRoute.Application || !item.RequiresEvaluation)
    throw new InvalidOperationException("Feedback did not produce the expected non-Skill application proposal.");
var second = await intake.ProcessAsync(session, feedback, new("example-completion-policy-v1"));
if (second.Items.Single().Outcome != HarnessIntakeOutcome.AlreadyProcessed) throw new InvalidOperationException("Intake repeated the same work.");
Console.WriteLine(JsonSerializer.Serialize(new
{
    AutoHarnessIntake = "PASS", ActualAgentLoop = true, ActualFeedbackStore = true,
    ProposalKind = "CompletionCheck", DuplicatePrevented = true, Activated = false, AppliedSdkPatch = false,
    Evidence = item.Directory, Note = "Deterministic integration fixture; proposal requires host evaluation.",
}, new JsonSerializerOptions { WriteIndented = true }));

sealed class CompletionDiagnosis : IHarnessDiagnoser
{
    public Task<HarnessDiagnosis> DiagnoseAsync(HarnessEvidence evidence, CancellationToken ct)
    {
        if (evidence.Records.Any(r => r.Kind == StoreRecordKind.ToolCallCompleted))
            throw new InvalidOperationException("Fixture unexpectedly executed a check.");
        return Task.FromResult(new HarnessDiagnosis(HarnessRoute.Application,
            "Host fixture contract required check evidence, but the committed turn contains only a completion response.",
            [evidence.Feedback.RecordSequence]));
    }
}
sealed class CompletionPlan : IHarnessChangePlanner
{
    public Task<HarnessChangeProposal> ProposeAsync(HarnessEvidence e, HarnessDiagnosis d, CancellationToken ct)
        => Task.FromResult(new HarnessChangeProposal("Require host evidence before accepting completion.",
            d.EvidenceSequences, [new(HarnessAssetKind.CompletionCheck, "completion-policy",
                "{\"requireHostCheckEvidence\":true,\"failOnMissing\":true}")]));
}
sealed class ExampleClient : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        yield return new(ChatRole.Assistant, "Completed (integration fixture: no host check actually ran).");
    }
    public object? GetService(Type type, object? key = null) => null;
    public void Dispose() { }
}
