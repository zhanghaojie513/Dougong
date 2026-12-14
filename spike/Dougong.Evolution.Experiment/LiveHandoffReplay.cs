using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Dougong.Agent;
using Dougong.Ai;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    private static async Task<long> RunLiveHandoffReplayAsync(string repo, string directory, ChatProviderConfig config, CancellationToken ct, IHarnessExecutableExtension? extension = null)
    {
        var source = Path.Combine(repo, "artifacts", "auto-harness-real", "batch-v6", "20261210-075945-run-e03c52ec", "trials", "817361e1a4f641c1b29941eb81a3fe24");
        using var submission = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(source, "submission.json"), ct));
        using var transport = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(source, "repair", "transport-03.json"), ct));
        if (submission.RootElement.GetProperty("SubmissionDecision").ValueKind != JsonValueKind.Null || transport.RootElement.GetProperty("StopReason").GetString() != "max_tokens")
            throw new InvalidDataException("Pinned failed handoff changed");
        var elapsed = submission.RootElement.GetProperty("ElapsedSeconds").GetDouble();
        var remaining = 420 - elapsed;
        var priorCalls = Directory.GetFiles(Path.Combine(source, "repair"), "request-*.json").Length;
        if (remaining < 10 || priorCalls >= 12) throw new InvalidDataException("Pinned trace has no closure budget");
        string? text = null;
        foreach (var line in File.ReadLines(Path.Combine(source, "repair", "session.jsonl")).Where(l => l.StartsWith('{')))
        {
            using var row = JsonDocument.Parse(line);
            if (row.RootElement.GetProperty("Kind").GetString() == "ModelResponse" && row.RootElement.GetProperty("Payload").TryGetProperty("text", out var value)) text = value.GetString();
        }
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException("Pinned response missing");
        var dir = Path.Combine(directory, "live-handoff-replay"); var work = Path.Combine(dir, "workspace"); Directory.CreateDirectory(work);
        var code = await File.ReadAllTextAsync(Path.Combine(source, "repair", "workspace", "ToolResourceGate.cs"), ct);
        if (Program.Hash(code) != submission.RootElement.GetProperty("SourceHash").GetString()) throw new InvalidDataException("Pinned replay code differs");
        await File.WriteAllTextAsync(Path.Combine(work, "ToolResourceGate.cs"), code, ct);
        var state = new RepairState(work) { ExecutionExtension = extension, TargetFile = "ToolResourceGate.cs", TerminalSubmission = true, FinalRequestOnly = true, ReliableHandoff = true,
            RepairSeconds = (int)Math.Floor(remaining), SubmitAtRequest = 11, SubmitAfterSeconds = 0, SubmissionDirectory = Path.Combine(dir, "handoff"), RepairClock = Stopwatch.StartNew() };
        var id = Guid.NewGuid().ToString("N");
        await using var store = await JsonlAgentStore.OpenAsync(Path.Combine(dir, "session.jsonl"), id, ct);
        var dispatcher = new ToolDispatcher(new ExperimentApprover(), sessionId: id, store: store);
        dispatcher.Register(FinalGate(new RepairTool("submit_source", state), state));
        using var http = new HttpClient(new TransportTraceHandler(dir, new SocketsHttpHandler(), "disabled")) { Timeout = TimeSpan.FromSeconds(45) };
        var ledger = new UsageLedger();
        using var actual = new UsageRecordingChatClient(ChatClientFactory.Create(config, http), ledger, "live-closure-replay", config.Name, config.Model, config.Protocol);
        using var client = new RecordingClient(new ArchivedThenLiveClient(text, actual), dir, call =>
        {
            // First response is replayed, not a new provider call; it stands for the old final request.
            state.CurrentRequest = priorCalls + call - 1;
            state.SubmissionPhase = state.ClosureActive;
            return "Current source_hash: " + Program.Hash(code) + ". Submission only; no code edits.";
        }, (_, options) => ConfigureFinalRequest(state, state.CurrentRequest, options));
        var runtime = new LoopAgentRuntime(client, dispatcher, new FixedStoreAccessor(store))
        { SystemPrompt = "Submission-only integration replay. Use submit_source with the exact host-provided current hash. Do not edit source or claim the repair passes." };
        var events = new List<AgentEvent>();
        // Preserve the actual transport terminal fact for executable policy input; the replay is not a new provider call.
        if (extension is not null) File.Copy(Path.Combine(source, "repair", "transport-03.json"), Path.Combine(dir, "archived-terminal.json"));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(state.RepairSeconds));
        var decision = await ObserveWithHandoffAsync(runtime, new(id, "replay", [], "Replay of the prior truncated output; do not repair code.", 1), state, store, dir, events, deadline.Token);
        var tokens = RawReportedTokens(dir);
        await SaveAsync(dir, "receipt.json", new { Schema = "real-model-handoff-replay.v1", Source = source, RecordedResponseReplayed = true,
            RecordedResponseHash = Program.Hash(text), OriginalElapsedSeconds = elapsed, TransferredRemainingSeconds = state.RepairSeconds, OriginalProviderCalls = priorCalls,
            NewActualProviderCalls = ledger.Records.Count, TotalLogicalProviderCalls = state.CurrentRequest, NewReportedTokens = tokens, Decision = decision,
            SourceUnchanged = Program.Hash(await File.ReadAllTextAsync(Path.Combine(work, state.TargetFile), ct)) == Program.Hash(code),
            Scope = "Historical failure replay + actual live model submit only. No new repair generation, task-quality score or replacement of v6 results.",
            ElapsedSeconds = state.RepairClock.Elapsed.TotalSeconds, OriginalElapsedPlusClosure = elapsed + state.RepairClock.Elapsed.TotalSeconds }, CancellationToken.None);
        if (decision?.Accepted != true || tokens is null || ledger.Records.Count is < 1 or > 2 || state.CurrentRequest > 12)
            throw new InvalidDataException("Live replay did not produce a budgeted committed handoff");
        return tokens.Value;
    }
    private sealed class ArchivedThenLiveClient(string text, IChatClient actual) : IChatClient
    {
        private bool replayed;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (!replayed) { replayed = true; yield return new ChatResponseUpdate(ChatRole.Assistant, text) { FinishReason = ChatFinishReason.Length }; yield break; }
            await foreach (var update in actual.GetStreamingResponseAsync(messages, options, cancellationToken)) yield return update;
        }
        public object? GetService(Type type, object? key = null) => actual.GetService(type, key);
        public void Dispose() { } // actual client is owned by the host
    }
}
