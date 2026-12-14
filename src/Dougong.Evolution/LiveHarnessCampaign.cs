using System.Text.Json;

namespace Dougong.Evolution;

public enum HarnessSamplePartition { Development, Validation }
public sealed record HarnessLiveSample(string ObservationId, string FamilyId, HarnessSamplePartition Partition,
    HarnessExecutionCheckpoint Checkpoint, HarnessTaskEvaluation Evaluation, bool ExactUsageVerified,
    string EvidenceHash, bool UsedForGeneration = false);
/// <summary>Host authority verifies existing receipts, source and provider evidence without model calls or task reexecution.
/// Native Completed is insufficient. Return null while domain acceptance is unavailable.</summary>
public interface IHarnessLiveSampleVerifier
{
    Task<HarnessLiveSample?> VerifyAsync(HarnessLiveObservation observation, CancellationToken cancellationToken);
}
public sealed record HarnessLiveCampaignPolicy(string Id, string ConfigurationId,
    HarnessBundleVersion Original, HarnessBundle Candidate, IReadOnlyDictionary<string, HarnessSamplePartition> Families,
    IReadOnlyList<string> ExcludedSourceHashes)
{
    public string ActorModel { get; init; } = "";
    public string ActorProtocol { get; init; } = "";
    public int ActorMaximumOutputTokens { get; init; } = 8192;
    public IReadOnlyList<int> SubmissionPhaseOutputTokens { get; init; } = [256];
    public int MinimumFailuresPerPartition { get; init; } = 1;
    public int MinimumProtectionsPerPartition { get; init; } = 1;
    public HarnessPromotionPolicy Gates { get; init; } = new();
    public long MaximumCampaignTokens { get; init; } = 3_000_000;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(60);
    public string Currency { get; init; } = "PLAN";
}
public sealed record HarnessFrozenLiveSample(HarnessLiveObservation Observation, HarnessLiveSample Sample, string Kind);
public sealed record HarnessFrozenLiveSet(string PolicyId, string ConfigurationId, string ContentHash,
    IReadOnlyList<HarnessFrozenLiveSample> Samples);
public sealed record HarnessLivePipelineResult(string Stage, string Reason, HarnessEvolutionResult? Evaluation = null,
    HarnessDeliveryReceipt? Delivery = null);
public interface IHarnessLiveEvaluationPipeline
{
    Task<HarnessLivePipelineResult> RunAsync(HarnessFrozenLiveSet samples, CancellationToken cancellationToken);
}

/// <summary>Durable on-task trigger. No polling model calls. Captures all observations, qualifies with host evidence,
/// freezes sufficient independent samples, then starts exactly one measured pipeline. Interrupted evaluations are retained.</summary>
public sealed class HarnessLiveCampaign : IHarnessLiveCheckpointSink
{
    private readonly string _root;
    private readonly HarnessLiveCampaignPolicy _policy;
    private readonly IHarnessLiveSampleVerifier _verifier;
    private readonly IHarnessLiveEvaluationPipeline _pipeline;
    private readonly FileHarnessLiveObservationSink _inbox;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private int _scanCursor;
    public HarnessLiveCampaign(string root, HarnessLiveCampaignPolicy policy, IHarnessLiveSampleVerifier verifier, IHarnessLiveEvaluationPipeline pipeline)
    {
        HarnessBundleRules.CheckName(policy.Id);
        if (string.IsNullOrWhiteSpace(policy.ActorModel) || string.IsNullOrWhiteSpace(policy.ActorProtocol) || policy.ActorMaximumOutputTokens < 1
            || policy.SubmissionPhaseOutputTokens.Any(n => n < 1 || n > policy.ActorMaximumOutputTokens)
            || policy.MinimumFailuresPerPartition is < 1 or > 8 || policy.MinimumProtectionsPerPartition is < 1 or > 8 || policy.MaximumCampaignTokens <= 0
            || policy.Timeout <= TimeSpan.Zero || policy.Timeout > TimeSpan.FromHours(1) || policy.Families.Count < 2
            || policy.Families.Any(f => string.IsNullOrWhiteSpace(f.Key) || !Enum.IsDefined(f.Value))) throw new ArgumentException("Invalid live campaign policy.");
        _root = Path.Combine(Path.GetFullPath(root), policy.Id); Directory.CreateDirectory(_root);
        _policy = JsonSerializer.Deserialize<HarnessLiveCampaignPolicy>(JsonSerializer.Serialize(policy, HarnessBundleRules.Json), HarnessBundleRules.Json)!;
        _ = HarnessBundleRules.Freeze(_policy.Candidate);
        _verifier = verifier; _pipeline = pipeline; _inbox = new(_root);
    }
    public async Task RecordAsync(HarnessLiveObservation observation, CancellationToken cancellationToken)
    {
        await _inbox.RecordAsync(observation, cancellationToken);
        // No coordination lock or evaluator in the user turn. A paid evaluation may hold that lock for minutes.
        try { _wake.Release(); } catch (SemaphoreFullException) { }
    }
    public Task CheckpointAsync(HarnessLiveObservation observation, CancellationToken cancellationToken)
        => _inbox.CheckpointAsync(observation, cancellationToken);
    /// <summary>Recover coordination after process restart. Never repeats a claimed evaluation.</summary>
    public async Task<HarnessLivePipelineResult> AdvanceAsync(CancellationToken cancellationToken = default)
    {
        await using var lease = await HarnessFiles.Lock(Path.Combine(_root, "coordination.lock"), cancellationToken);
        await EnsurePolicy(cancellationToken);
        if (!File.Exists(Path.Combine(_root, "result.json")) && !File.Exists(Path.Combine(_root, "frozen.json"))) await QualifyInbox(cancellationToken);
        return await Advance(cancellationToken);
    }
    /// <summary>Qualify and freeze without starting evaluation; useful during host startup and read-only readiness checks.</summary>
    public async Task<HarnessLivePipelineResult> PrepareAsync(CancellationToken cancellationToken = default)
    {
        await using var lease = await HarnessFiles.Lock(Path.Combine(_root, "coordination.lock"), cancellationToken);
        await EnsurePolicy(cancellationToken);
        if (!File.Exists(Path.Combine(_root, "result.json")) && !File.Exists(Path.Combine(_root, "frozen.json"))) await QualifyInbox(cancellationToken);
        return await Advance(cancellationToken, prepareOnly: true);
    }
    /// <summary>End a host-bounded acquisition. Ready evidence follows normal gates; insufficient evidence becomes terminal.
    /// Later observations cannot reopen this campaign or silently start another paid acquisition.</summary>
    public async Task<HarnessLivePipelineResult> CompleteCollectionAsync(string reason, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 1000) throw new ArgumentException("Require a bounded host completion reason.", nameof(reason));
        await using var lease = await HarnessFiles.Lock(Path.Combine(_root, "coordination.lock"), cancellationToken);
        await EnsurePolicy(cancellationToken);
        if (!File.Exists(Path.Combine(_root, "result.json")) && !File.Exists(Path.Combine(_root, "frozen.json"))) await QualifyInbox(cancellationToken);
        var result = await Advance(cancellationToken);
        if (result.Stage != "WaitingForIndependentSamples") return result;
        result = new("CollectionClosedInsufficientEvidence", "Host completed acquisition: " + reason
            + ". Candidate benefit is unproven; no holdout consumption, delivery or activation. Start a separately declared campaign for a different objective.");
        await HarnessFiles.Publish(Path.Combine(_root, "result.json"), result, CancellationToken.None);
        try { _wake.Release(); } catch (SemaphoreFullException) { }
        return result;
    }

    private async Task QualifyInbox(CancellationToken ct)
    {
        var inbox = Path.Combine(_root, "observations"); if (!Directory.Exists(inbox)) return;
        var files = Directory.GetFiles(inbox, "*.json").Order(StringComparer.Ordinal).ToArray();
        var qualified = Path.Combine(_root, "qualified"); Directory.CreateDirectory(qualified);
        // Revisit unverified observations after independent host acceptance arrives. Round-robin avoids starvation.
        for (int i = 0; i < Math.Min(files.Length, 64); i++)
        {
            var file = files[_scanCursor++ % files.Length];
            var target = Path.Combine(qualified, Path.GetFileName(file)); if (File.Exists(target)) continue;
            var observation = JsonSerializer.Deserialize<HarnessLiveObservation>(await File.ReadAllTextAsync(file, ct), HarnessBundleRules.Json)!;
            if (observation.ConfigurationId != _policy.ConfigurationId) continue;
            var sample = await _verifier.VerifyAsync(observation, ct);
            var kind = Eligible(observation, sample);
            if (kind is not null) await HarnessFiles.Publish(target, new HarnessFrozenLiveSample(observation, sample!, kind), ct);
        }
    }
    /// <summary>Host-owned worker lifetime. Capturing a user turn never waits for a model evaluation.</summary>
    public async Task RunWorkerAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var result = await AdvanceAsync(cancellationToken);
            if (result.Stage is not ("WaitingForIndependentSamples" or "ReadyForEvaluation" or "DeliveryPending")) return;
            await _wake.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        }
    }
    private async Task EnsurePolicy(CancellationToken ct)
    {
        var path = Path.Combine(_root, "policy.json"); var bytes = JsonSerializer.SerializeToUtf8Bytes(_policy, HarnessBundleRules.Json);
        if (File.Exists(path))
        { if (!(await File.ReadAllBytesAsync(path, ct)).SequenceEqual(bytes)) throw new InvalidOperationException("Live campaign policy already frozen with another identity/configuration."); }
        else await HarnessFiles.WriteNew(path, bytes, ct);
    }
    private string? Eligible(HarnessLiveObservation observation, HarnessLiveSample? sample)
    {
        if (sample is null || sample.ObservationId != observation.Id || observation.ConfigurationId != _policy.ConfigurationId
            || (!observation.EnumerationCompleted && !sample.Checkpoint.Submitted) || observation.Cancelled || sample.UsedForGeneration
            || !_policy.Families.TryGetValue(sample.FamilyId, out var partition) || partition != sample.Partition
            || !sample.ExactUsageVerified || sample.Evaluation.Metrics is not { } metrics || metrics.Usage.Tokens is null
            || metrics.Usage.Tokens < 0 || metrics.Usage.Currency != _policy.Currency || string.IsNullOrWhiteSpace(sample.EvidenceHash)
            || metrics.Quality is < 0 or > 1 || metrics.ElapsedSeconds < 0
            || _policy.Gates.RequireCostMetrics && metrics.Usage.Cost is null
            || sample.Evaluation.Checks.Count == 0 || sample.Evaluation.Checks.Any(c => string.IsNullOrWhiteSpace(c.EvidenceId))
            || observation.ModelRequests.Count == 0 || observation.ModelRequests.Any(r => !r.StreamCompleted || r.FinishReason is null
                || r.ModelId != _policy.ActorModel || r.Protocol != _policy.ActorProtocol)) return null;
        var c = sample.Checkpoint;
        // A known smaller submission-only phase may protect a committed success; it cannot create a truncation failure.
        if (!observation.ModelRequests.Any(r => r.MaximumOutputTokens == _policy.ActorMaximumOutputTokens)
            || observation.ModelRequests.Any(r => r.MaximumOutputTokens != _policy.ActorMaximumOutputTokens
                && !(c.Submitted && r.MaximumOutputTokens is { } limit && _policy.SubmissionPhaseOutputTokens.Contains(limit)))) return null;
        if (_policy.ExcludedSourceHashes.Contains(c.SourceHash, StringComparer.Ordinal)) return null;
        if (c.Submitted && sample.Evaluation.Completed && sample.Evaluation.Passed && metrics.Quality == 1
            && sample.Evaluation.Checks.All(check => check.Passed)) return "protection";
        if (!c.Submitted && c.NativeCompleted && observation.NativeOutcome == Dougong.Agent.AgentRunOutcome.Completed
            && c.Truncated && observation.ModelRequests[^1].FinishReason == Microsoft.Extensions.AI.ChatFinishReason.Length.Value
            && observation.ModelRequests[^1].MaximumOutputTokens == _policy.ActorMaximumOutputTokens
            && HarnessExecutionBoundary.AllowsContinuation(c) && !sample.Evaluation.Passed) return "truncation-failure";
        return null;
    }
    private async Task<HarnessLivePipelineResult> Advance(CancellationToken ct, bool prepareOnly = false)
    {
        var resultPath = Path.Combine(_root, "result.json");
        if (File.Exists(resultPath))
        {
            var previous = JsonSerializer.Deserialize<HarnessLivePipelineResult>(await File.ReadAllTextAsync(resultPath, ct), HarnessBundleRules.Json)!;
            if (previous.Stage != "DeliveryPending" || prepareOnly) return previous;
            var deliverySet = JsonSerializer.Deserialize<HarnessFrozenLiveSet>(await File.ReadAllTextAsync(Path.Combine(_root, "frozen.json"), ct), HarnessBundleRules.Json)!;
            ValidateFrozen(deliverySet);
            await ReverifyFrozen(deliverySet, ct);
            var resumed = await _pipeline.RunAsync(deliverySet, ct);
            await HarnessFiles.Publish(resultPath, resumed, CancellationToken.None); return resumed;
        }
        var frozenPath = Path.Combine(_root, "frozen.json");
        HarnessFrozenLiveSet? frozen = null;
        if (File.Exists(frozenPath))
        {
            frozen = JsonSerializer.Deserialize<HarnessFrozenLiveSet>(await File.ReadAllTextAsync(frozenPath, ct), HarnessBundleRules.Json)!;
            if (File.Exists(Path.Combine(_root, "evaluation.claim")))
                return new("InterruptedEvaluation", "Evaluation already claimed; inspect original journals. No automatic rerun or replacement.");
        }
        if (frozen is null)
        {
            var qualified = Path.Combine(_root, "qualified"); var entries = new List<HarnessFrozenLiveSample>();
            if (Directory.Exists(qualified))
                foreach (var file in Directory.GetFiles(qualified, "*.json").Order(StringComparer.Ordinal))
                {
                    var item = JsonSerializer.Deserialize<HarnessFrozenLiveSample>(await File.ReadAllTextAsync(file, ct), HarnessBundleRules.Json)!;
                    if (Eligible(item.Observation, item.Sample) != item.Kind) throw new InvalidDataException("Qualified sample provenance changed.");
                    var verified = await _verifier.VerifyAsync(item.Observation, ct);
                    if (JsonSerializer.Serialize(verified, HarnessBundleRules.Json) != JsonSerializer.Serialize(item.Sample, HarnessBundleRules.Json))
                        throw new InvalidDataException("Stored qualification no longer matches host evidence.");
                    entries.Add(item);
                }
            // One sample per session and checkpoint. Shared source/context cannot appear in both partitions.
            entries = entries.GroupBy(e => e.Observation.SessionId, StringComparer.Ordinal).Select(g => g.First())
                .GroupBy(e => e.Sample.EvidenceHash, StringComparer.Ordinal).Select(g => g.First()).ToList();
            var conflicted = entries.GroupBy(e => e.Sample.Checkpoint.SourceHash, StringComparer.Ordinal)
                .Where(g => g.Select(e => e.Sample.Partition).Distinct().Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
            entries.RemoveAll(e => conflicted.Contains(e.Sample.Checkpoint.SourceHash));
            bool enough = Enum.GetValues<HarnessSamplePartition>().All(partition =>
                entries.Count(e => e.Sample.Partition == partition && e.Kind == "truncation-failure") >= _policy.MinimumFailuresPerPartition
                && entries.Count(e => e.Sample.Partition == partition && e.Kind == "protection") >= _policy.MinimumProtectionsPerPartition);
            if (!enough)
            {
                var waiting = new HarnessLivePipelineResult("WaitingForIndependentSamples", "Need verified failures and protections in both disjoint partitions; no model/evaluator call.");
                await HarnessFiles.Publish(Path.Combine(_root, "status.json"), new { waiting, Qualified = entries.Count,
                    Counts = Enum.GetValues<HarnessSamplePartition>().Select(p => new { Partition = p,
                        Failures = entries.Count(e => e.Sample.Partition == p && e.Kind == "truncation-failure"), Protections = entries.Count(e => e.Sample.Partition == p && e.Kind == "protection") }) }, ct);
                return waiting;
            }
            var ordered = Enum.GetValues<HarnessSamplePartition>().SelectMany(p => new[] { "truncation-failure", "protection" }
                .SelectMany(kind => entries.Where(e => e.Sample.Partition == p && e.Kind == kind).OrderBy(e => e.Observation.Id, StringComparer.Ordinal)
                    .Take(kind == "truncation-failure" ? _policy.MinimumFailuresPerPartition : _policy.MinimumProtectionsPerPartition)))
                .OrderBy(e => e.Observation.Id, StringComparer.Ordinal).ToArray();
            var hash = HarnessFiles.Hash(JsonSerializer.SerializeToUtf8Bytes(ordered, HarnessBundleRules.Json));
            frozen = new(_policy.Id, _policy.ConfigurationId, hash, ordered);
            await HarnessFiles.Publish(frozenPath, frozen, ct);
        }
        ValidateFrozen(frozen);
        if (prepareOnly) return new("ReadyForEvaluation", "Samples automatically frozen; host worker executes the queued evaluation outside the user turn.");
        await ReverifyFrozen(frozen, ct);
        await HarnessFiles.WriteNew(Path.Combine(_root, "evaluation.claim"), System.Text.Encoding.UTF8.GetBytes(frozen.ContentHash), ct);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(_policy.Timeout);
        var result = await _pipeline.RunAsync(frozen, deadline.Token);
        await HarnessFiles.Publish(resultPath, result, CancellationToken.None); return result;
    }
    private void ValidateFrozen(HarnessFrozenLiveSet frozen)
    {
        if (frozen.PolicyId != _policy.Id || frozen.ConfigurationId != _policy.ConfigurationId
            || HarnessFiles.Hash(JsonSerializer.SerializeToUtf8Bytes(frozen.Samples, HarnessBundleRules.Json)) != frozen.ContentHash)
            throw new InvalidDataException("Frozen live sample hash mismatch.");
    }
    private async Task ReverifyFrozen(HarnessFrozenLiveSet frozen, CancellationToken ct)
    {
        foreach (var item in frozen.Samples)
        {
            var verified = await _verifier.VerifyAsync(item.Observation, ct);
            if (Eligible(item.Observation, verified) != item.Kind
                || JsonSerializer.Serialize(verified, HarnessBundleRules.Json) != JsonSerializer.Serialize(item.Sample, HarnessBundleRules.Json))
                throw new InvalidDataException("Frozen sample no longer matches independent host evidence.");
        }
    }
}

/// <summary>Concrete bridge to the existing development → one-use validation → gated activation and delivery flow.
/// The host evaluator owns actual task execution and metrics. Frozen sample IDs are evaluator task IDs.</summary>
public sealed class MeasuredLiveHarnessPipeline(HarnessBundleStore store, HarnessLiveCampaignPolicy policy,
    IHarnessBundleEvaluator evaluator, Func<HarnessEvolutionResult, CancellationToken, Task<HarnessDeliveryReceipt?>> deliver,
    string stateRoot) : IHarnessLiveEvaluationPipeline
{
    private readonly HarnessLiveCampaignPolicy _policy = JsonSerializer.Deserialize<HarnessLiveCampaignPolicy>(JsonSerializer.Serialize(policy, HarnessBundleRules.Json), HarnessBundleRules.Json)!;
    public async Task<HarnessLivePipelineResult> RunAsync(HarnessFrozenLiveSet samples, CancellationToken ct)
    {
        if (samples.PolicyId != _policy.Id || samples.ConfigurationId != _policy.ConfigurationId
            || HarnessFiles.Hash(JsonSerializer.SerializeToUtf8Bytes(samples.Samples, HarnessBundleRules.Json)) != samples.ContentHash)
            throw new InvalidDataException("Measured pipeline received a mismatched frozen sample set.");
        var directory = Path.Combine(Path.GetFullPath(stateRoot), _policy.Id, samples.ContentHash); Directory.CreateDirectory(directory);
        await using var lease = await HarnessFiles.Lock(Path.Combine(directory, "pipeline.lock"), ct);
        var frozenPolicy = JsonSerializer.Serialize(_policy, HarnessBundleRules.Json);
        var policyPath = Path.Combine(directory, "policy.json");
        if (File.Exists(policyPath))
        { if (await File.ReadAllTextAsync(policyPath, ct) != frozenPolicy) throw new InvalidDataException("Measured pipeline policy drift."); }
        else await HarnessFiles.WriteNew(policyPath, System.Text.Encoding.UTF8.GetBytes(frozenPolicy), ct);
        var evaluationPath = Path.Combine(directory, "evaluation.json");
        HarnessEvolutionResult result;
        if (File.Exists(evaluationPath)) result = JsonSerializer.Deserialize<HarnessEvolutionResult>(await File.ReadAllTextAsync(evaluationPath, ct), HarnessBundleRules.Json)!;
        else
        {
            var started = Path.Combine(directory, "evaluation.started");
            if (File.Exists(started)) return new("InterruptedEvaluation", "Original measured attempt retained; no replay of incomplete tasks.");
            await HarnessFiles.WriteNew(started, System.Text.Encoding.UTF8.GetBytes(samples.ContentHash), ct);
            var active = await store.GetActiveAsync(_policy.Original.Name, ct);
            if (active?.Version != _policy.Original) return new("ActivationConflict", "Original bundle changed since campaign enrollment.");
            await HarnessFiles.Publish(Path.Combine(directory, "expected-activation.json"), active, ct);
            HarnessEvaluationTask[] Tasks(HarnessSamplePartition partition) => samples.Samples.Where(s => s.Sample.Partition == partition)
                .Select(s => new HarnessEvaluationTask(s.Observation.Id, "Frozen verified checkpoint " + s.Sample.EvidenceHash)).ToArray();
            // Observation/campaign names are storage identities. Re-labeling the same validation evidence must not create a fresh holdout.
            var validationIdentity = HarnessFiles.Hash(JsonSerializer.SerializeToUtf8Bytes(samples.Samples
                .Where(s => s.Sample.Partition == HarnessSamplePartition.Validation).Select(s => s.Sample.EvidenceHash).Order(StringComparer.Ordinal).ToArray(), HarnessBundleRules.Json));
            var plan = new HarnessEvolutionPlan(_policy.Original.Name, "live-evidence-" + validationIdentity, _policy.ConfigurationId,
                Tasks(HarnessSamplePartition.Development), Tasks(HarnessSamplePartition.Validation))
            { ValidationEvidenceIds = samples.Samples.Where(s => s.Sample.Partition == HarnessSamplePartition.Validation).Select(s => s.Sample.EvidenceHash).ToArray(),
                Gates = _policy.Gates, Repeats = 1, MaximumRounds = 1, MaximumTaskExecutions = 128, MaximumCampaignTokens = _policy.MaximumCampaignTokens,
                MaximumCampaignCost = null, Currency = _policy.Currency, Timeout = _policy.Timeout, Promotion = HarnessPromotionMode.CandidateOnly };
            result = await new HarnessEvolutionEngine(store, new FrozenCandidate(_policy.Candidate, _policy.Currency), evaluator).RunAsync(plan, ct);
            await HarnessFiles.Publish(evaluationPath, result, CancellationToken.None);
        }
        HarnessDeliveryReceipt? receipt = null;
        if (result.Outcome == HarnessEvolutionOutcome.ValidatedCandidate)
        {
            var path = Path.Combine(directory, "delivery.json");
            if (File.Exists(path)) receipt = JsonSerializer.Deserialize<HarnessDeliveryReceipt>(await File.ReadAllTextAsync(path, ct), HarnessBundleRules.Json);
            else
            {
                try
                {
                    receipt = await deliver(result, ct);
                    if (receipt is null) return new("DeliveryPending", "Accepted change has no delivery receipt; evaluation is retained.", result);
                    await HarnessFiles.Publish(path, receipt, CancellationToken.None);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                { return new("DeliveryPending", "Accepted evaluation retained; delivery failed: " + ex.GetType().Name, result); }
                catch (OperationCanceledException)
                { return new("DeliveryPending", "Delivery cancelled; accepted evaluation retained without task replay.", result); }
            }
            var executable = _policy.Candidate.Assets.SingleOrDefault(a => a.Kind == HarnessAssetKind.ExecutionExtension);
            var expectedPackage = executable is null ? result.Candidate!.ContentHash
                : JsonSerializer.Deserialize<HarnessExtensionReference>(executable.Content, HarnessBundleRules.Json)!.PackageHash;
            if (receipt is null || receipt.PackageHash != expectedPackage || string.IsNullOrWhiteSpace(receipt.Kind) || string.IsNullOrWhiteSpace(receipt.Location))
                return new("DeliveryPending", "Delivery receipt does not identify the independently accepted package; no activation.", result);
            var expected = JsonSerializer.Deserialize<HarnessBundleActivation>(await File.ReadAllTextAsync(Path.Combine(directory, "expected-activation.json"), ct), HarnessBundleRules.Json)!;
            var reason = "Live campaign " + _policy.Id + " " + samples.ContentHash;
            var current = await store.GetActiveAsync(_policy.Original.Name, ct);
            HarnessBundleActivation activation;
            if (current is not null && current.Version == result.Candidate && current.Revision == expected.Revision + 1 && current.Reason == reason) activation = current;
            else
            {
                try { activation = await store.ActivateAsync(result.Candidate!, expected.Revision, reason, ct); }
                catch (InvalidOperationException) { return new("ActivationConflict", "Accepted package delivered; active revision changed, no overwrite.", result, receipt); }
            }
            await HarnessFiles.Publish(Path.Combine(directory, "activation.json"), activation, CancellationToken.None);
            return new("Promoted", "Independent development and one-use validation passed; delivered then atomically activated in the host store.", result, receipt);
        }
        return new(result.Outcome.ToString(), result.Reason, result, receipt);
    }
    private sealed class FrozenCandidate(HarnessBundle bundle, string currency) : IHarnessBundleOptimizer
    {
        public Task<HarnessOptimizationProposal> ProposeAsync(HarnessOptimizationRequest request, CancellationToken ct)
            => Task.FromResult(new HarnessOptimizationProposal(bundle, "Evaluate the previously frozen executable recovery candidate; no new generation.",
                request.Observations.Select(o => o.TaskId).ToArray(), new(0, null, currency)));
    }
}
