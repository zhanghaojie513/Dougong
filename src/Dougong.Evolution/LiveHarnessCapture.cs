using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dougong.Agent;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution;

public sealed record HarnessLiveModelObservation(int Request, string? FinishReason, bool StreamCompleted,
    long? InputTokens, long? OutputTokens, long? TotalTokens, string ResponseStreamHash, decimal ElapsedSeconds)
{
    public string? ModelId { get; init; }
    public string? Protocol { get; init; }
    public int? MaximumOutputTokens { get; init; }
    public long? CacheReadTokens { get; init; }
    public long? CacheCreationTokens { get; init; }
}
public sealed record HarnessLiveObservation(string Id, string SessionId, string TurnId, string ConfigurationId,
    AgentRunOutcome? NativeOutcome, bool EnumerationCompleted, bool Cancelled, decimal ElapsedSeconds,
    IReadOnlyList<HarnessLiveModelObservation> ModelRequests)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public HarnessDailyFeedback? Daily { get; init; }
}
public interface IHarnessLiveObservationSink
{
    Task RecordAsync(HarnessLiveObservation observation, CancellationToken cancellationToken);
}
public interface IHarnessLiveCheckpointSink : IHarnessLiveObservationSink
{
    /// <summary>Provisional evidence after each request. Never eligible for evaluation until a final observation exists.</summary>
    Task CheckpointAsync(HarnessLiveObservation observation, CancellationToken cancellationToken);
}

/// <summary>Passive capture shared by a runtime and its client. Never changes prompts, options, tools or events.
/// Raw text, arguments, credentials and user input are not persisted. An observation is not an acceptance result.</summary>
public sealed class HarnessLiveCapture(IHarnessLiveObservationSink sink, string configurationId,
    TimeSpan minimumDuration, Action<string>? diagnostic = null)
{
    public bool EvaluateDailyTasks { get; init; }
    private readonly IHarnessLiveObservationSink _sink = sink ?? throw new ArgumentNullException(nameof(sink));
    private readonly string _configurationId = configurationId;
    private readonly TimeSpan _minimumDuration = minimumDuration;
    private sealed class Scope
    {
        internal readonly string Id = Guid.NewGuid().ToString("N");
        internal required string SessionId;
        internal required string TurnId;
        internal readonly Stopwatch Clock = Stopwatch.StartNew();
        internal readonly List<HarnessLiveModelObservation> Requests = [];
        internal int Sequence;
    }
    private readonly AsyncLocal<Scope?> _scope = new();
    public IChatClient WrapClient(IChatClient client) => new ObservedClient(this, client);
    public IAgentRuntime WrapRuntime(IAgentRuntime runtime) => new ObservedRuntime(this, runtime);
    private void Warn(Exception ex) { try { diagnostic?.Invoke("Harness capture incomplete: " + ex.GetType().Name); } catch { } }
    private static long? CacheCreation(UsageDetails? usage) => usage?.AdditionalCounts is { } counts
        && counts.TryGetValue("anthropic.cache_creation_input_tokens", out var count) ? count : null;
    private async Task Checkpoint(Scope scope)
    {
        if (_sink is not IHarnessLiveCheckpointSink checkpoints) return;
        try
        {
            HarnessLiveModelObservation[] requests; lock (scope.Requests) requests = scope.Requests.OrderBy(r => r.Request).ToArray();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await checkpoints.CheckpointAsync(new(scope.Id, scope.SessionId, scope.TurnId, _configurationId, null,
                false, false, (decimal)scope.Clock.Elapsed.TotalSeconds, requests), limit.Token);
        }
        catch (Exception ex) { Warn(ex); }
    }

    private sealed class ObservedRuntime(HarnessLiveCapture owner, IAgentRuntime inner) : IAgentRuntime
    {
        public async IAsyncEnumerable<AgentEvent> RunAsync(AgentRunRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            DailyEvaluator? daily = owner.EvaluateDailyTasks ? new() : null;
            var scope = new Scope { SessionId = request.SessionId, TurnId = request.TurnId };
            var clock = Stopwatch.StartNew(); bool completed = false; AgentRunOutcome? outcome = null;
            try
            {
                await using var iterator = inner.RunAsync(request, cancellationToken).GetAsyncEnumerator(cancellationToken);
                while (true)
                {
                    // Async iterator yields restore ExecutionContext. Rebind for EVERY MoveNext, not just the first one.
                    var previous = owner._scope.Value; owner._scope.Value = scope;
                    bool moved;
                    try { moved = await iterator.MoveNextAsync().ConfigureAwait(false); }
                    finally { owner._scope.Value = previous; }
                    if (!moved) break;
                    var evt = iterator.Current;
                    if (evt is AgentEvent.RunFinished finished) outcome = finished.Outcome;
                    try { daily?.Observe(evt); }
                    catch (Exception ex) { daily = null; owner.Warn(ex); }
                    yield return evt;
                }
                completed = true;
            }
            finally
            {
                clock.Stop();
                HarnessLiveModelObservation[] requests; lock (scope.Requests) requests = scope.Requests.OrderBy(r => r.Request).ToArray();
                if (clock.Elapsed >= owner._minimumDuration || requests.Any(r => r.FinishReason == ChatFinishReason.Length.Value))
                {
                    try
                    {
                        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        var final = new HarnessLiveObservation(scope.Id, request.SessionId, request.TurnId,
                            owner._configurationId, outcome, completed, cancellationToken.IsCancellationRequested,
                            (decimal)clock.Elapsed.TotalSeconds, requests);
                        if (daily != null)
                        {
                            try { final = final with { Daily = daily.Finish(request, final) }; }
                            catch (Exception ex) { owner.Warn(ex); }
                        }
                        await owner._sink.RecordAsync(final, limit.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) { owner.Warn(ex); } // Capture failure cannot turn a real user task into a success or failure.
                }
            }
        }
    }
    private sealed class ObservedClient(HarnessLiveCapture owner, IChatClient inner) : IChatClient
    {
        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var scope = owner._scope.Value;
            if (scope is null) return await inner.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
            int sequence = Interlocked.Increment(ref scope.Sequence); var clock = Stopwatch.StartNew(); ChatResponse? response = null;
            try { return response = await inner.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false); }
            finally
            {
                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(response?.Text ?? "")));
                var maximum = options?.MaxOutputTokens; string? protocol = null;
                if (response?.AdditionalProperties?.TryGetValue("dougong.maximum-output-tokens", out var requested) == true && requested is int limit) maximum = limit;
                if (response?.AdditionalProperties?.TryGetValue("dougong.protocol", out var wireProtocol) == true && wireProtocol is string named) protocol = named;
                lock (scope.Requests) scope.Requests.Add(new(sequence, response?.FinishReason?.Value, response is not null,
                    response?.Usage?.InputTokenCount, response?.Usage?.OutputTokenCount, response?.Usage?.TotalTokenCount,
                    hash, (decimal)clock.Elapsed.TotalSeconds) { ModelId = response?.ModelId ?? options?.ModelId, Protocol = protocol, MaximumOutputTokens = maximum,
                        CacheReadTokens = response?.Usage?.CachedInputTokenCount,
                        CacheCreationTokens = CacheCreation(response?.Usage) });
                await owner.Checkpoint(scope).ConfigureAwait(false);
            }
        }
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var scope = owner._scope.Value;
            if (scope is null)
            { await foreach (var item in inner.GetStreamingResponseAsync(messages, options, cancellationToken).ConfigureAwait(false)) yield return item; yield break; }
            int sequence = Interlocked.Increment(ref scope.Sequence); var clock = Stopwatch.StartNew();
            string? finish = null; string? model = options?.ModelId; string? protocol = null; int? maximum = options?.MaxOutputTokens; UsageDetails? usage = null; bool complete = false;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            try
            {
                await foreach (var item in inner.GetStreamingResponseAsync(messages, options, cancellationToken).ConfigureAwait(false))
                {
                    if (item.FinishReason is { } reason) finish = reason.Value;
                    if (!string.IsNullOrWhiteSpace(item.ModelId)) model = item.ModelId;
                    if (item.AdditionalProperties?.TryGetValue("dougong.maximum-output-tokens", out var requested) == true && requested is int limit) maximum = limit;
                    if (item.AdditionalProperties?.TryGetValue("dougong.protocol", out var wireProtocol) == true && wireProtocol is string named) protocol = named;
                    // Preserve the last reported snapshot. Do not guess cache counts or missing totals.
                    foreach (var content in item.Contents.OfType<UsageContent>()) usage = content.Details;
                    hash.AppendData(Encoding.UTF8.GetBytes(item.Text));
                    yield return item;
                }
                complete = true;
            }
            finally
            {
                lock (scope.Requests) scope.Requests.Add(new(sequence, finish, complete, usage?.InputTokenCount,
                    usage?.OutputTokenCount, usage?.TotalTokenCount, Convert.ToHexString(hash.GetHashAndReset()), (decimal)clock.Elapsed.TotalSeconds)
                    { ModelId = model, Protocol = protocol, MaximumOutputTokens = maximum, CacheReadTokens = usage?.CachedInputTokenCount,
                        CacheCreationTokens = CacheCreation(usage) });
                await owner.Checkpoint(scope).ConfigureAwait(false);
            }
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => inner.GetService(serviceType, serviceKey);
        public void Dispose() { } // host owns the original client
    }
}

/// <summary>Atomic immutable final observations and provisional per-request progress. Domain validation is separate.</summary>
public sealed class FileHarnessLiveObservationSink(string root) : IHarnessLiveCheckpointSink
{
    private readonly string _root = Path.GetFullPath(root);
    public async Task CheckpointAsync(HarnessLiveObservation observation, CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(observation.Id, "N", out _) || observation.EnumerationCompleted) throw new InvalidDataException("Invalid provisional checkpoint.");
        var directory = Path.Combine(_root, "progress", observation.Id); Directory.CreateDirectory(directory);
        var request = observation.ModelRequests.Max(r => r.Request);
        await HarnessFiles.Publish(Path.Combine(directory, "request-" + request.ToString("D4") + ".json"), observation, cancellationToken);
    }
    public async Task RecordAsync(HarnessLiveObservation observation, CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(observation.Id, "N", out _)) throw new InvalidDataException("Invalid observation identity.");
        var directory = Path.Combine(_root, "observations"); Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, observation.Id + ".json");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(observation, HarnessBundleRules.Json);
        if (bytes.Length > 1024 * 1024) throw new InvalidDataException("Observation exceeds storage bound.");
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try { await HarnessFiles.WriteNew(temporary, bytes, cancellationToken); File.Move(temporary, path); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
