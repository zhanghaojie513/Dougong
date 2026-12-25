using System.Text;
using System.Text.Json;

namespace Dougong.Evolution;

/// <summary>Thresholds governing when clustered intake signals trigger Expert or Meta evolution handlers.</summary>
public sealed record AutoHarnessOrchestratorOptions
{
    public int MinimumSessions { get; init; } = 2;
    public int MaxClustersPerRun { get; init; } = 2;
}

/// <summary>Sanitized work order built from a repeated cross-session issue cluster.</summary>
public sealed record HarnessClusterWorkOrder(
    string ClusterId,
    HarnessIssueCluster Cluster,
    IReadOnlyList<HarnessEvaluationTask> ExtractedTasks,
    IReadOnlyList<string> FailureSummaries);

/// <summary>Durable outcome recorded for one clustered evolution dispatch.</summary>
public sealed record HarnessClusterOutcome(
    string ClusterId,
    HarnessRoute Route,
    string Signal,
    string Stage,
    string Reason,
    string? DeliveryLocation = null,
    Uri? PullRequest = null,
    bool Activated = false);

/// <summary>Combined output of one intake + clustering + evolution dispatch cycle.</summary>
public sealed record AutoHarnessOrchestrationResult(
    AutoHarnessScheduleResult Schedule,
    IReadOnlyList<HarnessClusterOutcome> Dispatched);

/// <summary>
/// Single-entry Auto Harness orchestrator connecting <see cref="AutoHarnessScheduler"/>, <see cref="HarnessTaskFactory"/>,
/// and host-wired Expert (M2) or Meta (M3) evolution handlers.
/// Claims each unique issue cluster durably before dispatching so repeated polls never re-run finished or interrupted work.
/// Installing the type starts no background work and never activates bundles or pushes remote PRs without host policy.
/// </summary>
public sealed class AutoHarnessOrchestrator
{
    private readonly string _intakeRoot;
    private readonly string _clusterRoot;
    private readonly AutoHarnessScheduler _scheduler;
    private readonly Func<HarnessClusterWorkOrder, CancellationToken, Task<HarnessClusterOutcome>>? _applicationHandler;
    private readonly Func<HarnessClusterWorkOrder, CancellationToken, Task<HarnessClusterOutcome>>? _sdkHandler;

    public AutoHarnessOrchestrator(
        string root,
        IHarnessDiagnoser diagnoser,
        Func<HarnessClusterWorkOrder, CancellationToken, Task<HarnessClusterOutcome>>? applicationHandler = null,
        Func<HarnessClusterWorkOrder, CancellationToken, Task<HarnessClusterOutcome>>? sdkHandler = null,
        IHarnessChangePlanner? intakeApplicationPlanner = null,
        IHarnessChangePlanner? intakeSdkPlanner = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(diagnoser);
        var fullRoot = Path.GetFullPath(root);
        _intakeRoot = Path.Combine(fullRoot, "intake");
        _clusterRoot = Path.Combine(fullRoot, "clusters");
        Directory.CreateDirectory(_intakeRoot);
        Directory.CreateDirectory(_clusterRoot);
        _scheduler = new AutoHarnessScheduler(_intakeRoot, diagnoser, intakeApplicationPlanner, intakeSdkPlanner);
        _applicationHandler = applicationHandler;
        _sdkHandler = sdkHandler;
    }

    public async Task<AutoHarnessOrchestrationResult> RunOnceAsync(
        IReadOnlyList<AutoHarnessSessionSource> sessions,
        AutoHarnessPolicy policy,
        AutoHarnessOrchestratorOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(policy);
        options ??= new();
        if (options.MinimumSessions < 2 || options.MaxClustersPerRun is < 1 or > 16)
            throw new ArgumentException("Invalid orchestrator options.", nameof(options));

        var schedule = await _scheduler.ProcessAsync(sessions, policy, ct).ConfigureAwait(false);
        var outcomes = new List<HarnessClusterOutcome>();
        var eligible = schedule.Aggregates.Clusters
            .Where(c => c.Sessions >= options.MinimumSessions && c.Route is HarnessRoute.Application or HarnessRoute.Sdk)
            .ToArray();

        var newlyClaimed = 0;
        foreach (var cluster in eligible)
        {
            ct.ThrowIfCancellationRequested();
            var clusterId = ComputeClusterId(policy.PolicyId, cluster);
            var dir = Path.Combine(_clusterRoot, clusterId);
            Directory.CreateDirectory(dir);
            var claimPath = Path.Combine(dir, "claim.json");
            var resultPath = Path.Combine(dir, "result.json");

            if (File.Exists(claimPath))
            {
                if (File.Exists(resultPath))
                {
                    var prior = JsonSerializer.Deserialize<HarnessClusterOutcome>(
                        await File.ReadAllBytesAsync(resultPath, ct).ConfigureAwait(false), HarnessBundleRules.Json)
                        ?? throw new InvalidDataException("Corrupted cluster result.");
                    outcomes.Add(prior with { Stage = "AlreadyProcessed", Reason = "Previously " + prior.Stage + ": " + prior.Reason });
                }
                else
                {
                    outcomes.Add(new HarnessClusterOutcome(clusterId, cluster.Route, cluster.Signal, "InterruptedClaim",
                        "Existing cluster claim has no finished result; inspect persisted state before explicit recovery."));
                }
                continue;
            }

            if (newlyClaimed >= options.MaxClustersPerRun) break;

            var handler = cluster.Route == HarnessRoute.Application ? _applicationHandler : _sdkHandler;
            if (handler is null)
            {
                outcomes.Add(new HarnessClusterOutcome(clusterId, cluster.Route, cluster.Signal, "NoHandler",
                    $"No evolution handler configured for route {cluster.Route}."));
                continue;
            }

            var workOrder = await BuildWorkOrderAsync(clusterId, cluster, ct).ConfigureAwait(false);
            try
            {
                await using var claim = new FileStream(claimPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await JsonSerializer.SerializeAsync(claim, new
                {
                    clusterId,
                    policy.PolicyId,
                    cluster.Route,
                    cluster.Signal,
                    cluster.WorkItemIds,
                    claimedAt = DateTimeOffset.UtcNow
                }, HarnessBundleRules.Json, ct).ConfigureAwait(false);
            }
            catch (IOException) when (File.Exists(claimPath))
            {
                outcomes.Add(new HarnessClusterOutcome(clusterId, cluster.Route, cluster.Signal, "InterruptedClaim",
                    "Concurrent cluster claim already exists."));
                continue;
            }

            newlyClaimed++;
            await HarnessFiles.Publish(Path.Combine(dir, "work-order.json"), workOrder, CancellationToken.None).ConfigureAwait(false);
            try
            {
                var result = await handler(workOrder, ct).ConfigureAwait(false)
                    ?? throw new InvalidDataException("Cluster handler returned null outcome.");
                var normalized = result with { ClusterId = clusterId, Route = cluster.Route, Signal = cluster.Signal };
                await HarnessFiles.Publish(resultPath, normalized, CancellationToken.None).ConfigureAwait(false);
                outcomes.Add(normalized);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                var failed = new HarnessClusterOutcome(clusterId, cluster.Route, cluster.Signal, "Failed",
                    $"Handler failed with {ex.GetType().Name}: {HarnessEvidenceRedaction.Redact(ex.Message)}");
                await HarnessFiles.Publish(resultPath, failed, CancellationToken.None).ConfigureAwait(false);
                outcomes.Add(failed);
            }
        }

        return new AutoHarnessOrchestrationResult(schedule, Array.AsReadOnly(outcomes.ToArray()));
    }

    public async Task RunAsync(
        Func<CancellationToken, Task<IReadOnlyList<AutoHarnessSessionSource>>> sources,
        AutoHarnessPolicy policy,
        TimeSpan interval,
        Action<AutoHarnessOrchestrationResult> observe,
        AutoHarnessOrchestratorOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(observe);
        if (interval <= TimeSpan.Zero || interval > TimeSpan.FromHours(24))
            throw new ArgumentOutOfRangeException(nameof(interval));

        using var timer = new PeriodicTimer(interval);
        do
        {
            var result = await RunOnceAsync(await sources(ct).ConfigureAwait(false), policy, options, ct).ConfigureAwait(false);
            observe(result);
        } while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
    }

    private async Task<HarnessClusterWorkOrder> BuildWorkOrderAsync(
        string clusterId,
        HarnessIssueCluster cluster,
        CancellationToken ct)
    {
        var evidences = new List<HarnessEvidence>();
        var summaries = new List<string>();
        foreach (var workItemId in cluster.WorkItemIds.Order(StringComparer.Ordinal))
        {
            var evPath = Path.Combine(_intakeRoot, workItemId, "evidence.json");
            if (!File.Exists(evPath)) continue;
            var ev = JsonSerializer.Deserialize<HarnessEvidence>(
                await File.ReadAllBytesAsync(evPath, ct).ConfigureAwait(false), HarnessBundleRules.Json);
            if (ev is null) continue;
            evidences.Add(ev);
            var note = string.IsNullOrWhiteSpace(ev.Feedback.Note)
                ? $"session={ev.SessionId} category={ev.Feedback.Category} signal={cluster.Signal}"
                : $"session={ev.SessionId} category={ev.Feedback.Category} note={ev.Feedback.Note}";
            summaries.Add(HarnessEvidenceRedaction.Redact(note));
        }

        var tasks = HarnessTaskFactory.FromEvidenceItems(evidences);
        return new HarnessClusterWorkOrder(
            clusterId,
            cluster,
            Array.AsReadOnly(tasks.ToArray()),
            Array.AsReadOnly(summaries.ToArray()));
    }

    private static string ComputeClusterId(string policyId, HarnessIssueCluster cluster)
    {
        var canonical = JsonSerializer.Serialize(new
        {
            policyId,
            route = cluster.Route.ToString(),
            cluster.Signal,
            workItems = cluster.WorkItemIds.Order(StringComparer.Ordinal).ToArray()
        }, HarnessBundleRules.Json);
        return HarnessFiles.Hash(Encoding.UTF8.GetBytes(canonical));
    }
}
