using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Dougong.Agent;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    private static async Task<Check[]> CheckReliableHandoffAsync(string root, CancellationToken ct)
    {
        var repo = new DirectoryInfo(AppContext.BaseDirectory); while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "Dougong.slnx"))) repo = repo.Parent;
        if (repo is null) throw new IOException("Repository missing");
        var prior = Path.Combine(repo.FullName, "artifacts", "auto-harness-real", "batch-v6", "20261210-075945-run-e03c52ec", "trials", "817361e1a4f641c1b29941eb81a3fe24", "repair");
        using var transport = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(prior, "transport-03.json"), ct));
        if (transport.RootElement.GetProperty("StopReason").GetString() != "max_tokens" || !transport.RootElement.GetProperty("HasTerminalSignal").GetBoolean()) throw new InvalidDataException("Pinned truncation trace differs");
        string? archived = null;
        foreach (var line in File.ReadLines(Path.Combine(prior, "session.jsonl")).Where(l => l.StartsWith('{')))
        {
            using var row = JsonDocument.Parse(line);
            if (row.RootElement.GetProperty("Kind").GetString() == "ModelResponse" && row.RootElement.GetProperty("Payload").TryGetProperty("text", out var text)) archived = text.GetString();
        }
        if (string.IsNullOrWhiteSpace(archived)) throw new InvalidDataException("Pinned truncated response missing");
        Directory.CreateDirectory(root);
        await SaveAsync(root, "replay-source.json", new { Source = prior, StopReason = "max_tokens", TextHash = Program.Hash(archived), TextCharacters = archived.Length,
            Scope = "Deterministic infrastructure replay of actual recorded output; no provider calls, network timing or new repair-quality evidence" }, ct);
        async Task<(SubmissionDecision? Decision, RepairState State, ClosureReplayClient Client, List<AgentEvent> Events, string Directory)> Scenario(string name, string mode = "submit", int offset = 0, int reviews = 0, bool exhaustedTime = false, bool failedCommit = false)
        {
            var directory = Path.Combine(root, name); var work = Path.Combine(directory, "workspace"); Directory.CreateDirectory(work);
            const string source = "class C { int Value => 1; }";
            await File.WriteAllTextAsync(Path.Combine(work, "Target.cs"), source, ct);
            var state = new RepairState(work) { TargetFile = "Target.cs", TerminalSubmission = true, FinalRequestOnly = true, ReliableHandoff = true,
                RepairSeconds = exhaustedTime ? 0 : 420, SubmitAfterSeconds = 180, SubmitAtRequest = 11,
                SubmissionDirectory = Path.Combine(directory, "handoff"), ContractReviewCalls = reviews, RepairClock = Stopwatch.StartNew() };
            var id = Guid.NewGuid().ToString("N");
            await using var backing = await JsonlAgentStore.OpenAsync(Path.Combine(directory, "session.jsonl"), id, ct);
            IAgentStore store = failedCommit ? new FailSubmissionCommitStore(backing, false) : backing;
            var dispatch = new ToolDispatcher(new ExperimentApprover(), sessionId: id, store: store);
            foreach (var tool in new[] { "submit_source", "replace_text" }) dispatch.Register(FinalGate(new RepairTool(tool, state), state));
            var model = new ClosureReplayClient(archived, Program.Hash(source), mode);
            using var client = new RecordingClient(model, directory, call =>
            { state.CurrentRequest = call + offset; state.SubmissionPhase = state.ClosureActive; return "control current hash=" + Program.Hash(source); },
                (_, options) => ConfigureFinalRequest(state, state.CurrentRequest, options));
            var runtime = new LoopAgentRuntime(client, dispatch, new FixedStoreAccessor(store));
            var events = new List<AgentEvent>();
            var decision = await ObserveWithHandoffAsync(runtime, new(id, "repair", [], "control replay", 12), state, store, directory, events, ct);
            return (decision, state, model, events, directory);
        }
        var checks = new List<Check>();
        var good = await Scenario("recorded-truncation");
        checks.Add(new("closure-replays-real-truncation-and-commits-submit", good.Decision?.Accepted == true && good.Client.Calls == 2 && good.State.ClosureAttempts == 1,
            "actual archived text first completes natively; subsequent real SDK tool path commits source receipt"));
        using var second = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(good.Directory, "request-02.json"), ct));
        checks.Add(new("closure-advertises-only-submit-and-output256", second.RootElement.GetProperty("Tools").GetArrayLength() == 1
            && second.RootElement.GetProperty("Tools")[0].GetProperty("Name").GetString() == "submit_source" && second.RootElement.GetProperty("MaxOutputTokens").GetInt32() == 256,
            "recorded declaration is bounded, not just a prose request"));
        checks.Add(new("closure-excludes-truncated-response-from-new-input", !second.RootElement.GetProperty("Messages").EnumerateArray().Any(m => m.GetProperty("Text").GetString()?.Contains(archived, StringComparison.Ordinal) == true),
            "fresh submission-only turn does not replay the long response"));
        checks.Add(new("closure-preserves-native-finish-and-independent-success", good.Events.OfType<AgentEvent.RunFinished>().Count() == 1
            && await ReadSubmittedSourceAsync(good.State.Submission!, ct) == "class C { int Value => 1; }", "no fabricated Completed or edited repair; receipt is not a behavioral pass"));
        var calls = await Scenario("request-budget-exhausted", offset: 11);
        var shared = await Scenario("shared-budget-exhausted", offset: 9, reviews: 2);
        checks.Add(new("closure-respects-original-shared-request-budget", calls.Client.Calls == 1 && calls.Decision is null && shared.Client.Calls == 1 && shared.Decision is null,
            "neither repair nor review quota can be reset for closure"));
        var timed = await Scenario("time-exhausted", exhaustedTime: true);
        checks.Add(new("closure-does-not-reset-task-deadline", timed.Client.Calls == 1 && timed.Decision is null, "no continuation when original time has expired"));
        var stubborn = await Scenario("stubborn-plain-text", mode: "text");
        checks.Add(new("closure-stops-after-two-attempts-without-inventing-receipt", stubborn.Client.Calls == 3 && stubborn.State.ClosureAttempts == 2
            && stubborn.Decision is null && stubborn.State.Submission is null, "bounded unsuccessful closure remains incomplete"));
        var mixed = await Scenario("mixed-call", mode: "mixed");
        checks.Add(new("closure-blocks-edit-and-rejects-mixed-submit", mixed.Decision?.Accepted == false && mixed.Client.Calls == 2
            && await File.ReadAllTextAsync(Path.Combine(mixed.State.Work, mixed.State.TargetFile), ct) == "class C { int Value => 1; }", "execution guard and committed only-call rule both apply"));
        var failed = await Scenario("failed-commit", failedCommit: true);
        checks.Add(new("closure-rejects-uncommitted-tool-completion", failed.Decision?.Accepted != true && failed.Client.Calls == 2, "a local snapshot cannot replace store durability"));
        var reserve = new RepairState(good.State.Work) { TargetFile = "Target.cs", ReliableHandoff = true, TerminalSubmission = true, SourceValidationRequired = true };
        checks.Add(new("closure-preserves-time-reserve-for-current-source-checks", !CanContinueHandoff(reserve, 89) && CanContinueHandoff(reserve, 90)
            && !CanContinueHandoff(good.State, 125), "reserve for missing checks is enforced; completed submissions cannot be reopened"));
        return checks.ToArray();
    }
    private sealed class ClosureReplayClient(string text, string hash, string mode) : IChatClient
    {
        internal int Calls;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            if (++Calls == 1) { yield return new ChatResponseUpdate(ChatRole.Assistant, text) { FinishReason = ChatFinishReason.Length }; yield break; }
            if (mode == "text") { yield return new ChatResponseUpdate(ChatRole.Assistant, "no handoff"); yield break; }
            var contents = new List<AIContent>();
            if (mode == "mixed") contents.Add(new FunctionCallContent("edit-" + Calls, "replace_text", new Dictionary<string, object?> { ["old_text"] = "1", ["new_text"] = "2" }));
            contents.Add(new FunctionCallContent("submit-" + Calls, "submit_source", new Dictionary<string, object?> { ["source_hash"] = hash }));
            yield return new ChatResponseUpdate(ChatRole.Assistant, contents);
        }
        public object? GetService(Type type, object? key = null) => null;
        public void Dispose() { }
    }
}
