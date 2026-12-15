using System.Text.Json;

namespace Dougong.Evolution;

/// <summary>Host check of one completed request. One stable ID per real request, including retries.</summary>
public sealed record HarnessHealthSample(string Id, HarnessBundleBinding Binding, bool Passed, string EvidenceId);
public sealed record HarnessHealthWindow(HarnessBundleActivation Active, IReadOnlyList<HarnessHealthSample> Samples);
public sealed record HarnessCycle(string Stage, long Revision, string? RunId = null);

/// <summary>Bounded, revision-scoped monitoring. Only validated revisions explicitly owned by this supervisor may be rolled back.</summary>
public sealed class ContinuousAutoHarness
{
    private readonly HarnessBundleStore store;
    private readonly AutoHarness engine;
    private readonly string name;
    private readonly string directory;
    private readonly int window;
    private readonly int failures;
    private readonly string[] exports;
    private readonly Func<HarnessHealthWindow, CancellationToken, Task<HarnessEvolutionPlan?>> nextPlan;
    private sealed record State(long Revision, string? ManagedHash, string? PendingClaim, string? RunId, string[] Consumed);

    public ContinuousAutoHarness(HarnessBundleStore store, AutoHarness engine, string bundleName,
        Func<HarnessHealthWindow, CancellationToken, Task<HarnessEvolutionPlan?>> nextPlan,
        int windowSize, int failureThreshold, IReadOnlyList<string>? exportableTools = null)
    {
        HarnessBundleRules.CheckName(bundleName);
        if (windowSize is < 2 or > 1024 || failureThreshold < 1 || failureThreshold > windowSize)
            throw new ArgumentOutOfRangeException(nameof(windowSize));
        this.store = store;
        this.engine = engine;
        if (!ReferenceEquals(store, engine.Store)) throw new ArgumentException("Use the coordinator's store.");
        this.nextPlan = nextPlan ?? throw new ArgumentNullException(nameof(nextPlan));
        name = bundleName;
        window = windowSize;
        failures = failureThreshold;
        exports = exportableTools?.ToArray() ?? [];
        directory = store.MonitorDirectory(name);
    }

    private string StatePath => Path.Combine(directory, "state.json");
    private string Samples(long revision) => Path.Combine(directory, "samples-" + revision + ".json");

    private static async Task<T> Read<T>(string path, T fallback, CancellationToken ct)
    {
        if (!File.Exists(path)) return fallback;
        var bytes = await HarnessFiles.ReadBounded(path, 16 * 1024 * 1024, ct);
        return JsonSerializer.Deserialize<T>(bytes, HarnessBundleRules.Json) ?? throw new InvalidDataException("Invalid monitor state.");
    }

    /// <summary>Only host-graded samples bound to the current revision enter the window.</summary>
    public async Task<bool> RecordAsync(HarnessHealthSample sample, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sample.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(sample.EvidenceId);
        if (sample.Id.Length > 256 || sample.EvidenceId.Length > 512 || sample.Binding.Version.Name != name)
            throw new ArgumentException("Invalid sample.");
        using var lease = await HarnessFiles.Lock(Path.Combine(directory, "writer"), ct);
        var active = await store.GetActiveAsync(name, ct);
        if (active == null || sample.Binding.ActivationRevision != active.Revision || sample.Binding.Version != active.Version)
            return false;
        if (await store.FindBindingAsync(sample.Binding.SessionId, name, ct) != sample.Binding) return false;
        var path = Samples(active.Revision);
        var seen = Directory.CreateDirectory(Path.Combine(directory, "seen-" + active.Revision)).FullName;
        string Marker(string key) => Path.Combine(seen, HarnessFiles.Hash(System.Text.Encoding.UTF8.GetBytes(key)));
        var idMarker = Marker("request:" + sample.Id);
        var evidenceMarker = Marker("evidence:" + sample.EvidenceId);
        if (File.Exists(idMarker) || File.Exists(evidenceMarker)) return false;
        var rows = await Read(path, new List<HarnessHealthSample>(), ct);
        if (rows.Any(r => r.Id == sample.Id || r.EvidenceId == sample.EvidenceId)) return false;
        // Persist deduplication markers before evicting a row from the bounded window.
        foreach (var row in rows.Take(Math.Max(0, rows.Count + 1 - window)))
        {
            await HarnessFiles.Publish(Marker("request:" + row.Id), true, ct);
            await HarnessFiles.Publish(Marker("evidence:" + row.EvidenceId), true, ct);
        }
        rows.Add(sample);
        await HarnessFiles.Publish(path, rows.TakeLast(window), ct);
        return true;
    }

    /// <summary>Explicitly adopt a deployed version backed by a successful evaluation in the same store.</summary>
    public async Task<HarnessCycle> TrackValidatedActivationAsync(string runId, CancellationToken ct = default)
    {
        using var lease = await HarnessFiles.Lock(Path.Combine(directory, "worker"), ct);
        var journal = await store.ReadRunJournalAsync(runId, ct);
        var result = journal.GetProperty("result").Deserialize<HarnessEvolutionResult>(HarnessBundleRules.Json);
        var active = await store.GetActiveAsync(name, ct) ?? throw new InvalidOperationException("Missing deployment.");
        if (journal.GetProperty("stage").GetString() != "finished" || result?.RunId != runId ||
            result.Outcome is not (HarnessEvolutionOutcome.Promoted or HarnessEvolutionOutcome.ValidatedCandidate) ||
            result.Candidate != active.Version || result.Original != active.PreviousVersion)
            throw new InvalidOperationException("Deployment lacks matching successful evaluation evidence.");
        var state = await Read(StatePath, new State(active.Revision, null, null, null, []), ct);
        if (state.PendingClaim != null) throw new InvalidOperationException("Resolve the pending campaign first.");
        if (state.Revision == active.Revision && state.ManagedHash == active.Version.ContentHash)
            return new("Monitoring", active.Revision, state.RunId);
        var confirmed = await store.GetActiveAsync(name, ct);
        if (confirmed != active) throw new InvalidOperationException("Deployment changed during adoption.");
        await HarnessFiles.Publish(StatePath, new State(active.Revision, active.Version.ContentHash, null, runId, []), ct);
        await HarnessFiles.Publish(Path.Combine(directory, "adopted-" + active.Revision + ".json"),
            new { runId, active }, ct);
        return new("Monitoring", active.Revision, runId);
    }

    public async Task<HarnessCycle> AdvanceAsync(CancellationToken ct = default)
    {
        using var lease = await HarnessFiles.Lock(Path.Combine(directory, "worker"), ct);
        var active = await store.GetActiveAsync(name, ct) ?? throw new InvalidOperationException("Activate a baseline.");
        var state = await Read(StatePath, new State(active.Revision, null, null, null, []), ct);
        if (state.Revision != active.Revision)
        {
            // Recover a promotion committed immediately before a process exit.
            var owned = state.PendingClaim != null && active.Revision == state.Revision + 1 &&
                active.Reason == AutoHarness.ActivationReason(state.PendingClaim);
            state = new(active.Revision, owned ? active.Version.ContentHash : null, null, null, []);
            await HarnessFiles.Publish(StatePath, state, ct);
        }
        if (state.PendingClaim != null)
        {
            // The previous lease is gone. Consume its window even when the outcome is unknown.
            await HarnessFiles.Publish(StatePath, state with { PendingClaim = null }, ct);
            return new("InterruptedWindowRetired", active.Revision, state.RunId);
        }
        var rows = await Read(Samples(active.Revision), new List<HarnessHealthSample>(), ct);
        if (rows.Count < window || rows.Count(r => !r.Passed) < failures)
            return new("Monitoring", active.Revision);
        if (state.ManagedHash == active.Version.ContentHash && active.PreviousVersion != null)
        {
            var previous = await store.RollbackAsync(name, active.Revision, "Host health threshold crossed", ct);
            await HarnessFiles.Publish(StatePath, new State(previous.Revision, null, null, null, []), CancellationToken.None);
            return new("RolledBack", previous.Revision, state.RunId);
        }
        if (rows.Any(r => state.Consumed.Contains(r.Id))) return new("AwaitingFreshWindow", active.Revision);
        var plan = await nextPlan(new(active, rows.AsReadOnly()), ct);
        if (plan == null) return new("AwaitingEvidence", active.Revision);
        if (plan.BundleName != name || plan.ValidationEvidenceIds == null || plan.Promotion != HarnessPromotionMode.Automatic)
            throw new InvalidDataException("Monitoring requires a matching automatic plan with one-use validation IDs.");
        var claim = Guid.NewGuid().ToString("N");
        state = new(active.Revision, null, claim, null, rows.Select(r => r.Id).ToArray());
        await HarnessFiles.Publish(StatePath, state, ct);
        var result = await engine.OptimizeAtRevisionAsync(plan, exports, active, claim, ct);
        var current = result.Activation ?? active;
        var completed = new State(current.Revision, result.Activation?.Version.ContentHash, null, result.Evaluation.RunId,
            result.Activation == null ? state.Consumed : []);
        await HarnessFiles.Publish(StatePath, completed, CancellationToken.None);
        return new(result.Activation == null ? result.Evaluation.Outcome.ToString() : "Promoted", current.Revision, result.Evaluation.RunId);
    }

    public async Task RunAsync(TimeSpan interval, Action<HarnessCycle> observe, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(interval);
        do
        {
            HarnessCycle cycle;
            try { cycle = await AdvanceAsync(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is IOException or TimeoutException or HttpRequestException)
            {
                cycle = new("Retryable:" + ex.GetType().Name, 0);
            }
            observe(cycle);
        } while (await timer.WaitForNextTickAsync(ct));
    }
}
