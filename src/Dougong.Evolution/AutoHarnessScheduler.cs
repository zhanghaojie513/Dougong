using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution;

/// <summary>Persistent counters for explicit intake runs. Counts are local observations, not quality scores.</summary>
public sealed record AutoHarnessRunStats(int Runs, int Sessions, int WorkItems, int ReviewReady, int Deferred,
    int Failed, int Clusters, DateTimeOffset? LastRunUtc);

/// <summary>One host-supplied session and its feedback store.</summary>
public sealed record AutoHarnessSessionSource(IAgentStore Session, IMessageFeedbackStore Feedback);

/// <summary>Result of one scheduled intake pass. Aggregation never activates a candidate.</summary>
public sealed record AutoHarnessScheduleResult(bool Complete, string Reason, IReadOnlyList<HarnessIntakeResult> Sessions,
    HarnessAggregateReport Aggregates, AutoHarnessRunStats Stats);

/// <summary>Host-invoked intake across sessions, with durable stats and cross-session clustering.
/// Interrupted claims are not retried. Installing the type starts no background work.</summary>
public sealed class AutoHarnessScheduler
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly AutoHarnessIntake _intake;
    private readonly AutoHarnessAggregator _aggregator;
    private readonly string _statsPath;

    public AutoHarnessScheduler(string root, IHarnessDiagnoser diagnoser,
        IHarnessChangePlanner? applicationPlanner = null, IHarnessChangePlanner? sdkPlanner = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var directory = Path.GetFullPath(root);
        Directory.CreateDirectory(directory);
        _intake = new(directory, diagnoser, applicationPlanner, sdkPlanner);
        _aggregator = new(directory);
        _statsPath = Path.Combine(directory, "stats.json");
    }

    public async Task<AutoHarnessScheduleResult> ProcessAsync(IReadOnlyList<AutoHarnessSessionSource> sessions,
        AutoHarnessPolicy policy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sessions); ArgumentNullException.ThrowIfNull(policy);
        if (sessions.Count is < 1 or > 128) throw new ArgumentException("Supply 1 to 128 sessions.", nameof(sessions));
        var results = new List<HarnessIntakeResult>();
        foreach (var source in sessions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(source.Session); ArgumentNullException.ThrowIfNull(source.Feedback);
            results.Add(await _intake.ProcessAsync(source.Session, source.Feedback, policy, cancellationToken));
        }
        var aggregates = await _aggregator.AggregateAsync(cancellationToken);
        var previous = await ReadStatsAsync(cancellationToken);
        var items = results.SelectMany(r => r.Items).ToArray();
        var stats = new AutoHarnessRunStats(previous.Runs + 1, sessions.Count, previous.WorkItems + items.Length,
            previous.ReviewReady + items.Count(i => i.Outcome == HarnessIntakeOutcome.ReviewReady),
            previous.Deferred + items.Count(i => i.Outcome == HarnessIntakeOutcome.Deferred),
            previous.Failed + items.Count(i => i.Outcome == HarnessIntakeOutcome.Failed),
            aggregates.Clusters.Count, DateTimeOffset.UtcNow);
        await File.WriteAllBytesAsync(_statsPath, JsonSerializer.SerializeToUtf8Bytes(stats, Json), cancellationToken);
        var complete = results.All(r => r.Complete);
        return new(complete, complete ? "Sessions inspected; proposals remain unvalidated." : "One or more sessions were incomplete.",
            results, aggregates, stats);
    }

    public async Task RunAsync(Func<CancellationToken, Task<IReadOnlyList<AutoHarnessSessionSource>>> sources,
        AutoHarnessPolicy policy, TimeSpan interval, Action<AutoHarnessScheduleResult> observe, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sources); ArgumentNullException.ThrowIfNull(observe);
        if (interval <= TimeSpan.Zero || interval > TimeSpan.FromHours(24)) throw new ArgumentOutOfRangeException(nameof(interval));
        using var timer = new PeriodicTimer(interval);
        do
        {
            var result = await ProcessAsync(await sources(cancellationToken), policy, cancellationToken);
            observe(result);
        } while (await timer.WaitForNextTickAsync(cancellationToken));
    }

    private async Task<AutoHarnessRunStats> ReadStatsAsync(CancellationToken ct)
    {
        if (!File.Exists(_statsPath)) return new(0, 0, 0, 0, 0, 0, 0, null);
        return JsonSerializer.Deserialize<AutoHarnessRunStats>(await File.ReadAllBytesAsync(_statsPath, ct), Json)
            ?? throw new InvalidDataException("Invalid scheduler stats.");
    }
}
