using System.Runtime.CompilerServices;
using System.Text.Json;
using Dougong.Agent;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private static async Task<Check[]> CheckSubmissionAsync(string root, CancellationToken ct)
    {
        Directory.CreateDirectory(root);
        const string original = "class C { int M() => 1; }\n";
        var checks = new List<Check>();
        var direct = Path.Combine(root, "direct");
        Directory.CreateDirectory(direct);
        await File.WriteAllTextAsync(Path.Combine(direct, "Target.cs"), original, ct);
        var directState = new RepairState(direct) { TargetFile = "Target.cs", TerminalSubmission = true, SubmissionDirectory = Path.Combine(root, "direct-handoff") };
        var dispatcher = new ToolDispatcher(new ExperimentApprover(), workspace: direct);
        dispatcher.Register(new RepairTool("submit_source", directState));
        dispatcher.Register(new RepairTool("replace_text", directState));
        async Task<JsonElement> Call(string tool, object args)
        {
            var r = await dispatcher.DispatchAsync(new(Guid.NewGuid().ToString("N"), tool, JsonSerializer.SerializeToElement(args)), ct);
            return r.Result?.Content ?? JsonSerializer.SerializeToElement(new { error = "dispatcher-rejected" });
        }
        var denied = await Call("submit_source", new { source_hash = Program.Hash(original), path = "Driver.cs" });
        var selector = await Call("submit_source", new { source_hash = Program.Hash(original), cases = "acceptance" });
        var stale = await Call("submit_source", new { source_hash = "stale" });
        checks.Add(new("submit-rejects-stale-path-and-selector", new[] { denied, selector, stale }.All(r => r.TryGetProperty("error", out _)) && directState.Submission is null && !Directory.Exists(directState.SubmissionDirectory), "no receipt or snapshot before a valid exact-version handoff"));
        var submit = await Call("submit_source", new { source_hash = Program.Hash(original) });
        var frozen = await ReadSubmittedSourceAsync(directState.Submission!, ct);
        var after = await Call("replace_text", new { old_text = "1", new_text = "2" });
        checks.Add(new("submit-freezes-and-denies-further-writes", submit.GetProperty("submitted").GetBoolean() && frozen == original && after.GetProperty("error").GetString() == "source-already-submitted"
            && await File.ReadAllTextAsync(Path.Combine(direct, "Target.cs"), ct) == original, "submission seals the version and rejects later edits"));
        checks.Add(new("submit-does-not-claim-check-success", directState.Verifications == 0 && directState.LastPassHash is null, "submission is an attempt, not a public/hidden pass or extra verification budget"));
        await File.WriteAllTextAsync(Path.Combine(direct, "Target.cs"), "external change", ct);
        checks.Add(new("submit-snapshot-independent-of-workspace", await ReadSubmittedSourceAsync(directState.Submission!, ct) == original, "grading source is the frozen snapshot, not later workspace content"));
        await File.WriteAllTextAsync(directState.Submission!.SnapshotPath, "tampered", ct);
        var tamperRejected = false;
        try { _ = await ReadSubmittedSourceAsync(directState.Submission, ct); }
        catch (InvalidDataException) { tamperRejected = true; }
        checks.Add(new("submit-rejects-tampered-snapshot", tamperRejected, "snapshot digest is checked before scoring"));

        async Task<(SubmissionDecision? Decision, SubmissionModel Client, List<AgentEvent> Events, RepairState State)> Scenario(string name, int rounds, bool mixed = false, bool failedCommit = false, bool prose = false, bool corruptCommit = false)
        {
            var directory = Path.Combine(root, name);
            var work = Path.Combine(directory, "workspace");
            Directory.CreateDirectory(work);
            await File.WriteAllTextAsync(Path.Combine(work, "Target.cs"), original, ct);
            var state = new RepairState(work) { TargetFile = "Target.cs", TerminalSubmission = true, SubmissionDirectory = Path.Combine(directory, "handoff") };
            var id = Guid.NewGuid().ToString("N");
            await using var backing = await JsonlAgentStore.OpenAsync(Path.Combine(directory, "session.jsonl"), id, ct);
            IAgentStore store = failedCommit || corruptCommit ? new FailSubmissionCommitStore(backing, corruptCommit) : backing;
            var dispatch = new ToolDispatcher(new ExperimentApprover(), sessionId: id, turnId: "submit-check", workspace: work, store: store);
            dispatch.Register(new RepairTool("submit_source", state));
            dispatch.Register(new RepairTool("replace_text", state));
            var client = new SubmissionModel(Program.Hash(original), mixed, prose);
            using var ownedClient = client;
            var runtime = new LoopAgentRuntime(client, dispatch, new FixedStoreAccessor(store));
            var events = new List<AgentEvent>();
            var decision = await ObserveRepairAsync(runtime, new AgentRunRequest(id, "submit-check", [], "test handoff", rounds), state, store, directory, events, ct);
            return (decision, client, events, state);
        }
        var lastRound = await Scenario("last-round", 1);
        checks.Add(new("submit-last-round-needs-no-extra-response", lastRound.Decision?.Accepted == true && lastRound.Client.Calls == 1 && !lastRound.Events.OfType<AgentEvent.RunFinished>().Any(),
            "host accepts a committed receipt on the final request without fabricating native Completed"));
        var early = await Scenario("early", 3);
        checks.Add(new("submit-stops-further-model-calls", early.Decision?.Accepted == true && early.Client.Calls == 1, "host stops SDK enumeration before another request"));
        var mixed = await Scenario("mixed", 3, mixed: true);
        checks.Add(new("submit-rejects-mixed-batch", mixed.Decision is { Accepted: false, Reason: "submit-must-be-only-call" } && mixed.Client.Calls == 1
            && await File.ReadAllTextAsync(Path.Combine(mixed.State.Work, "Target.cs"), ct) == original, "mixed submit/edit response is not scored and later edit never executes"));
        var failed = await Scenario("failed-store", 1, failedCommit: true);
        checks.Add(new("submit-requires-committed-tool-completion", failed.State.Submission is not null && failed.Decision is { Accepted: false, Reason: "submission-completion-not-committed" },
            "receipt and successful tool projection alone cannot bypass store failure"));
        var corrupt = await Scenario("corrupt-store", 1, corruptCommit: true);
        checks.Add(new("submit-requires-matching-committed-hash", corrupt.State.Submission is not null && corrupt.Decision is { Accepted: false, Reason: "submission-completion-not-committed" },
            "a persisted success for a different hash cannot authorize this receipt"));
        var bare = await Scenario("bare-prose", 1, prose: true);
        var native = bare.Events.OfType<AgentEvent.RunFinished>().Last().Outcome;
        checks.Add(new("submit-protocol-is-distinct-from-legacy-completion", native == AgentRunOutcome.Completed && bare.Decision is null
            && !CanScoreRepair(true, true, null, native, null) && CanScoreRepair(false, true, null, native, null)
            && CanScoreRepair(true, true, null, null, lastRound.Decision) && !CanScoreRepair(true, false, null, null, lastRound.Decision),
            "new protocol requires receipt and loaded Skill; old native completion rule remains unchanged"));
        return checks.ToArray();
    }

    private sealed class FailSubmissionCommitStore(IAgentStore inner, bool corrupt = false) : IAgentStore
    {
        public string SessionId => inner.SessionId;
        public StoreDurability Durability => inner.Durability;
        public ValueTask CommitAsync(StoreRecord record, CancellationToken cancellationToken = default)
        {
            if (record.Kind == StoreRecordKind.ToolCallCompleted)
            {
                if (!corrupt) return ValueTask.FromException(new IOException("Injected completion commit failure"));
                record = record with { Payload = JsonSerializer.SerializeToElement(new
                {
                    id = record.Payload.GetProperty("id").GetString(), tool = "submit_source", outcome = "Succeeded", diagnostic = (string?)null,
                    content = JsonSerializer.Serialize(new { submitted = true, sourceHash = "wrong-version" }),
                }) };
            }
            return inner.CommitAsync(record, cancellationToken);
        }
        public IAsyncEnumerable<StoreRecord> ReadCommittedAsync(CancellationToken cancellationToken = default) => inner.ReadCommittedAsync(cancellationToken);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class SubmissionModel(string hash, bool mixed, bool prose) : IChatClient
    {
        internal int Calls;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (++Calls > 1) throw new InvalidOperationException("Unexpected extra model request");
            await Task.CompletedTask;
            if (prose) { yield return new ChatResponseUpdate(ChatRole.Assistant, "done"); yield break; }
            var contents = new List<AIContent> { new FunctionCallContent("submit-1", "submit_source", new Dictionary<string, object?> { ["source_hash"] = hash }) };
            if (mixed) contents.Add(new FunctionCallContent("later-edit", "replace_text", new Dictionary<string, object?> { ["old_text"] = "1", ["new_text"] = "2" }));
            yield return new ChatResponseUpdate(ChatRole.Assistant, contents);
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
