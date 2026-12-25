using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution;

/// <summary>One frozen evaluation pass against either the baseline or candidate clone of a validated SDK patch.</summary>
public sealed record MetaBehaviorEvaluationRequest(
    string CampaignId,
    string Phase,
    string Side,
    string WorkspaceDirectory,
    IReadOnlyList<HarnessEvaluationTask> Tasks);

/// <summary>Host-verified behavior evaluations for a single phase and side of a Meta campaign.</summary>
public sealed record MetaBehaviorEvaluationResult(IReadOnlyList<HarnessTaskEvaluation> Evaluations);

/// <summary>Host-owned evaluator that runs real Agent tasks against the pinned baseline and patched candidate clones.</summary>
public interface IMetaBehaviorEvaluator
{
    Task<MetaBehaviorEvaluationResult> EvaluateAsync(MetaBehaviorEvaluationRequest request, CancellationToken ct);
}

/// <summary>Frozen development and one-use validation tasks with acceptance gates for Meta SDK patch verification.</summary>
public sealed record MetaBehaviorPlan(
    string EvaluationSetId,
    IReadOnlyList<HarnessEvaluationTask> DevelopmentTasks,
    IReadOnlyList<HarnessEvaluationTask> ValidationTasks,
    HarnessPromotionPolicy? Gates = null);

/// <summary>Measured paired behavior comparison between baseline and candidate SDK clones.</summary>
public sealed record MetaBehaviorComparison(
    bool Passed,
    decimal BaselineDevelopmentQuality,
    decimal CandidateDevelopmentQuality,
    decimal BaselineValidationQuality,
    decimal CandidateValidationQuality,
    decimal DevelopmentDurationRatio,
    decimal DevelopmentTokenRatio,
    decimal ValidationDurationRatio,
    decimal ValidationTokenRatio,
    string Reason);

/// <summary>Fact-grounded pull request draft assembled from verified patch checks and optional behavior pairing.</summary>
public sealed record MetaPullRequestDraft(
    string Title,
    string Body,
    string PatchHash,
    string BaseCommit,
    SdkPatchValidationResult Validation,
    MetaBehaviorComparison? Behavior);

/// <summary>Delivery adapter invoked only after patch validation and paired behavior gates pass.</summary>
public interface IMetaPatchDelivery
{
    Task<Uri?> DeliverAsync(MetaPullRequestDraft draft, CancellationToken ct);
}

/// <summary>Outcome of a full Meta Harness campaign (agentic repair -> two-clone validation -> behavior pairing -> delivery).</summary>
public sealed record MetaHarnessResult(
    string CampaignId,
    string Stage,
    AgenticPatchResult Agentic,
    MetaBehaviorComparison? Behavior,
    MetaPullRequestDraft? Draft,
    Uri? PullRequest,
    string Reason);

/// <summary>Outcome of a multi-candidate Pareto Meta Harness tournament (holdout evaluated once on the selected dev winner).</summary>
public sealed record MetaHarnessTournamentResult(
    string CampaignId,
    string Stage,
    MetaHarnessResult? Winner,
    HarnessCandidateScore? WinnerScore,
    IReadOnlyList<HarnessCandidateScore> Scores,
    string Reason);

/// <summary>
/// End-to-end Meta Harness campaign for evolving base SDK code:
/// 1. Runs <see cref="AgenticPatchCampaign"/> in an isolated clone (explore -> reproduce -> edit -> verify).
/// 2. Independently verifies the diff in two fresh clones via <see cref="SdkPatchValidator"/>.
/// 3. Runs paired real-behavior evaluation on development and one-use holdout tasks comparing baseline vs candidate clones.
/// 4. Assembles a fact-grounded PR draft and invokes optional delivery only after all gates pass.
/// </summary>
public sealed class MetaHarnessCampaign
{
    private readonly string _root;
    private readonly AgenticPatchCampaign _agentic;

    public MetaHarnessCampaign(string root, IChatClient client, Func<UsageDetails, HarnessResourceUsage> meter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(meter);
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(_root);
        _agentic = new AgenticPatchCampaign(client, new SdkPatchValidator(Path.Combine(_root, "patches")), meter);
    }

    public async Task<MetaHarnessResult> RunAsync(
        string campaignId,
        SdkPatchValidationPlan patchPlan,
        IReadOnlyDictionary<string, string> failures,
        MetaBehaviorPlan? behaviorPlan = null,
        IMetaBehaviorEvaluator? behaviorEvaluator = null,
        AgenticPatchOptions? agenticOptions = null,
        IMetaPatchDelivery? delivery = null,
        CancellationToken ct = default)
    {
        HarnessBundleRules.CheckName(campaignId);
        if ((behaviorPlan is null) != (behaviorEvaluator is null))
            throw new ArgumentException("Provide both behaviorPlan and behaviorEvaluator together, or omit both.");
        if (behaviorPlan is not null) ValidateBehaviorPlan(behaviorPlan);

        var dir = Path.Combine(_root, "campaigns", campaignId);
        Directory.CreateDirectory(dir);
        await using var lease = new FileStream(Path.Combine(dir, "campaign.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        var resultPath = Path.Combine(dir, "result.json");
        if (File.Exists(resultPath))
            return JsonSerializer.Deserialize<MetaHarnessResult>(await File.ReadAllBytesAsync(resultPath, ct), HarnessBundleRules.Json)
                ?? throw new InvalidDataException("Corrupted campaign result.");

        var agenticResult = await _agentic.RunAsync(patchPlan, failures, agenticOptions, delivery: null, ct).ConfigureAwait(false);
        if (agenticResult.Validation is not { Outcome: SdkPatchValidationOutcome.ReviewReady, ImprovementObserved: true } validation)
        {
            var rejected = new MetaHarnessResult(campaignId, "PatchRejected", agenticResult, null, null, null,
                agenticResult.Validation?.Reason ?? agenticResult.Reason);
            await HarnessFiles.Publish(resultPath, rejected, CancellationToken.None).ConfigureAwait(false);
            return rejected;
        }

        MetaBehaviorComparison? behavior = null;
        if (behaviorPlan is not null && behaviorEvaluator is not null)
        {
            behavior = await EvaluateBehaviorAsync(campaignId, validation, behaviorPlan, behaviorEvaluator, ct).ConfigureAwait(false);
            await HarnessFiles.Publish(Path.Combine(dir, "behavior.json"), behavior, CancellationToken.None).ConfigureAwait(false);
            if (!behavior.Passed)
            {
                var failedBehavior = new MetaHarnessResult(campaignId, "BehaviorRejected", agenticResult, behavior, null, null, behavior.Reason);
                await HarnessFiles.Publish(resultPath, failedBehavior, CancellationToken.None).ConfigureAwait(false);
                return failedBehavior;
            }
        }

        var draft = BuildDraft(campaignId, agenticResult, validation, behavior);
        await HarnessFiles.Publish(Path.Combine(dir, "draft.json"), draft, CancellationToken.None).ConfigureAwait(false);

        Uri? pr = null;
        if (delivery is not null)
            pr = await delivery.DeliverAsync(draft, ct).ConfigureAwait(false);

        var completed = new MetaHarnessResult(
            campaignId,
            delivery is null ? "ReviewReady" : "Delivered",
            agenticResult,
            behavior,
            draft,
            pr,
            behavior is null
                ? "Validated patch ready for code review."
                : "Validated patch cleared development and one-use holdout behavior gates.");
        await HarnessFiles.Publish(resultPath, completed, CancellationToken.None).ConfigureAwait(false);
        return completed;
    }

    /// <summary>
    /// Multi-candidate Meta Harness tournament: runs up to <see cref="HarnessTournamentOptions.CandidateCount"/>
    /// agentic candidates with reflection feedback, scores verified patches on development behavior tasks,
    /// selects the Pareto-optimal development winner, and only then claims and evaluates the one-use validation holdout once.
    /// </summary>
    public async Task<MetaHarnessTournamentResult> RunTournamentAsync(
        string campaignId,
        SdkPatchValidationPlan patchPlan,
        IReadOnlyDictionary<string, string> failures,
        HarnessTournamentOptions tournament,
        HarnessReflectionLedger? ledger = null,
        MetaBehaviorPlan? behaviorPlan = null,
        IMetaBehaviorEvaluator? behaviorEvaluator = null,
        AgenticPatchOptions? agenticOptions = null,
        IMetaPatchDelivery? delivery = null,
        CancellationToken ct = default)
    {
        HarnessBundleRules.CheckName(campaignId);
        HarnessParetoTournament.ValidateOptions(tournament);
        if ((behaviorPlan is null) != (behaviorEvaluator is null))
            throw new ArgumentException("Provide both behaviorPlan and behaviorEvaluator together, or omit both.");
        if (behaviorPlan is not null) ValidateBehaviorPlan(behaviorPlan);

        var dir = Path.Combine(_root, "campaigns", campaignId);
        Directory.CreateDirectory(dir);
        await using var lease = new FileStream(Path.Combine(dir, "campaign.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        var tournamentResultPath = Path.Combine(dir, "tournament-result.json");
        if (File.Exists(tournamentResultPath))
            return JsonSerializer.Deserialize<MetaHarnessTournamentResult>(await File.ReadAllBytesAsync(tournamentResultPath, ct), HarnessBundleRules.Json)
                ?? throw new InvalidDataException("Corrupted tournament result.");

        agenticOptions ??= new AgenticPatchOptions();
        var scopeKey = string.IsNullOrWhiteSpace(agenticOptions.ReflectionScopeKey)
            ? $"meta:{campaignId}:{patchPlan.BaseCommit}"
            : agenticOptions.ReflectionScopeKey;

        var candidates = new List<((AgenticPatchResult Agentic, SdkPatchValidationResult? Validation, PairSummary? DevSummary) Item, HarnessCandidateScore Metrics)>();
        var sessionReflections = new List<string>(agenticOptions.PriorReflections ?? []);
        long usedTokens = 0;

        for (var i = 0; i < tournament.CandidateCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            var remaining = tournament.TotalMaxTokens - usedTokens;
            if (remaining < 1024) break;

            var combinedReflections = new List<string>();
            if (ledger is not null)
                combinedReflections.AddRange(await ledger.BuildReflectionLinesAsync(scopeKey, ct: ct).ConfigureAwait(false));
            foreach (var r in sessionReflections)
                if (!combinedReflections.Contains(r, StringComparer.Ordinal))
                    combinedReflections.Add(r);

            var attemptOpts = agenticOptions with
            {
                MaxTokens = Math.Min(agenticOptions.MaxTokens, remaining),
                PriorReflections = Array.AsReadOnly(combinedReflections.ToArray()),
                ReflectionScopeKey = scopeKey
            };

            var candId = $"{campaignId}-c{i + 1}";
            var attempt = await _agentic.RunAsync(patchPlan, failures, attemptOpts, delivery: null, ct).ConfigureAwait(false);
            if (attempt.Usage.Tokens is > 0) usedTokens = checked(usedTokens + attempt.Usage.Tokens.Value);

            var hyp = string.IsNullOrWhiteSpace(attempt.Hypothesis) ? candId : attempt.Hypothesis;
            if (attempt.Validation is not { Outcome: SdkPatchValidationOutcome.ReviewReady, ImprovementObserved: true } val)
            {
                var reason = attempt.Validation?.Reason ?? attempt.Reason;
                candidates.Add(((attempt, null, null), new HarnessCandidateScore(candId, false, 0m, 0m, 1m, 1m, 0, 0m, false, "PatchRejected: " + reason)));
                await RecordReflectionAsync(ledger, scopeKey, candId, hyp, "PatchRejected", false, reason, ct).ConfigureAwait(false);
                sessionReflections.Add($"Candidate {candId} failed patch validation ({hyp}): {reason}");
                continue;
            }

            var diffPath = Path.Combine(val.Directory, "candidate.diff");
            var diffLines = File.Exists(diffPath)
                ? HarnessParetoTournament.CountDiffLines(await File.ReadAllTextAsync(diffPath, ct).ConfigureAwait(false))
                : 0;

            if (behaviorPlan is not null && behaviorEvaluator is not null)
            {
                var gates = behaviorPlan.Gates ?? new HarnessPromotionPolicy();
                var baselineDir = Path.Combine(val.Directory, "baseline");
                var candidateDir = Path.Combine(val.Directory, "candidate");
                if (!Directory.Exists(baselineDir) || !Directory.Exists(candidateDir))
                {
                    const string missingErr = "Validated baseline/candidate clone directories are missing.";
                    candidates.Add(((attempt, val, null), new HarnessCandidateScore(candId, false, 0m, 0m, 1m, 1m, diffLines, 0m, false, "DevelopmentRejected: " + missingErr)));
                    await RecordReflectionAsync(ledger, scopeKey, candId, hyp, "DevelopmentRejected", false, missingErr, ct).ConfigureAwait(false);
                    continue;
                }
                var devTasks = Array.AsReadOnly(behaviorPlan.DevelopmentTasks.ToArray());
                var baseDev = await behaviorEvaluator.EvaluateAsync(new(candId, "development", "baseline", baselineDir, devTasks), ct).ConfigureAwait(false);
                var candDev = await behaviorEvaluator.EvaluateAsync(new(candId, "development", "candidate", candidateDir, devTasks), ct).ConfigureAwait(false);
                if (!TrySummarizePair("development", devTasks, baseDev, candDev, gates, requireGain: true, out var dev, out var devErr))
                {
                    candidates.Add(((attempt, val, null), new HarnessCandidateScore(candId, false, 0m, 0m, 1m, 1m, diffLines, 0m, false, "DevelopmentRejected: " + devErr)));
                    await RecordReflectionAsync(ledger, scopeKey, candId, hyp, "DevelopmentRejected", false, devErr!, ct).ConfigureAwait(false);
                    sessionReflections.Add($"Candidate {candId} failed development pairing ({hyp}): {devErr}");
                    continue;
                }

                var gain = dev.CandQuality - dev.BaseQuality;
                candidates.Add(((attempt, val, dev), new HarnessCandidateScore(
                    candId, true, gain, 0m, dev.DurationRatio, dev.TokenRatio, diffLines, 0m, false,
                    $"Dev gain {gain:F3}, duration {dev.DurationRatio:F3}x, tokens {dev.TokenRatio:F3}x, diff {diffLines} lines")));
                await RecordReflectionAsync(ledger, scopeKey, candId, hyp, "DevelopmentPassed", true, $"Dev gain {gain:F3}", ct).ConfigureAwait(false);
                sessionReflections.Add($"Prior passing candidate {candId} achieved dev gain {gain:F3} via '{hyp}'; try a cleaner or higher-gain alternative.");
            }
            else
            {
                candidates.Add(((attempt, val, null), new HarnessCandidateScore(
                    candId, true, 0m, 0m, 1m, 1m, diffLines, 0m, false,
                    $"ReviewReady without behavior pairing ({diffLines} diff lines)")));
                await RecordReflectionAsync(ledger, scopeKey, candId, hyp, "PatchVerified", true, "Passed two-clone validation", ct).ConfigureAwait(false);
                sessionReflections.Add($"Prior passing candidate {candId} passed checks via '{hyp}'; try a smaller or cleaner patch.");
            }
        }

        var selected = HarnessParetoTournament.SelectBest(candidates, tournament);
        if (selected.Winner.Agentic is null || selected.Winner.Validation is null)
        {
            var rejected = new MetaHarnessTournamentResult(campaignId, "NoPassingCandidate", null, null, selected.Scores, selected.Reason);
            await HarnessFiles.Publish(tournamentResultPath, rejected, CancellationToken.None).ConfigureAwait(false);
            return rejected;
        }

        var winAgentic = selected.Winner.Agentic;
        var winValidation = selected.Winner.Validation;
        MetaBehaviorComparison? finalBehavior = null;
        if (behaviorPlan is not null && behaviorEvaluator is not null && selected.Winner.DevSummary is { } devSum)
        {
            finalBehavior = await EvaluateHoldoutOnlyAsync(campaignId, winValidation, behaviorPlan, behaviorEvaluator, devSum, ct).ConfigureAwait(false);
            await HarnessFiles.Publish(Path.Combine(dir, "behavior.json"), finalBehavior, CancellationToken.None).ConfigureAwait(false);
            if (!finalBehavior.Passed)
            {
                var hyp = string.IsNullOrWhiteSpace(winAgentic.Hypothesis) ? campaignId : winAgentic.Hypothesis;
                await RecordReflectionAsync(ledger, scopeKey, campaignId, hyp, "HoldoutRejected", false, finalBehavior.Reason, ct).ConfigureAwait(false);
                var holdoutFail = new MetaHarnessResult(campaignId, "BehaviorRejected", winAgentic, finalBehavior, null, null, finalBehavior.Reason);
                var failedTourn = new MetaHarnessTournamentResult(campaignId, "BehaviorRejected", holdoutFail, selected.WinnerScore, selected.Scores, finalBehavior.Reason);
                await HarnessFiles.Publish(tournamentResultPath, failedTourn, CancellationToken.None).ConfigureAwait(false);
                return failedTourn;
            }
        }

        var draft = BuildDraft(campaignId, winAgentic, winValidation, finalBehavior);
        await HarnessFiles.Publish(Path.Combine(dir, "draft.json"), draft, CancellationToken.None).ConfigureAwait(false);
        Uri? pr = null;
        if (delivery is not null)
            pr = await delivery.DeliverAsync(draft, ct).ConfigureAwait(false);

        var winnerResult = new MetaHarnessResult(
            campaignId,
            delivery is null ? "ReviewReady" : "Delivered",
            winAgentic,
            finalBehavior,
            draft,
            pr,
            selected.Reason + (finalBehavior is null ? "" : " " + finalBehavior.Reason));
        await HarnessFiles.Publish(Path.Combine(dir, "result.json"), winnerResult, CancellationToken.None).ConfigureAwait(false);

        var completedTourn = new MetaHarnessTournamentResult(
            campaignId,
            winnerResult.Stage,
            winnerResult,
            selected.WinnerScore,
            selected.Scores,
            winnerResult.Reason);
        await HarnessFiles.Publish(tournamentResultPath, completedTourn, CancellationToken.None).ConfigureAwait(false);
        return completedTourn;
    }

    private async Task<MetaBehaviorComparison> EvaluateHoldoutOnlyAsync(
        string campaignId,
        SdkPatchValidationResult validation,
        MetaBehaviorPlan plan,
        IMetaBehaviorEvaluator evaluator,
        PairSummary dev,
        CancellationToken ct)
    {
        var gates = plan.Gates ?? new HarnessPromotionPolicy();
        var baselineDir = Path.Combine(validation.Directory, "baseline");
        var candidateDir = Path.Combine(validation.Directory, "candidate");
        var valTasks = Array.AsReadOnly(plan.ValidationTasks.ToArray());

        var holdoutDir = Path.Combine(_root, "holdouts");
        Directory.CreateDirectory(holdoutDir);
        var claimPath = Path.Combine(holdoutDir, HarnessFiles.Hash(Encoding.UTF8.GetBytes(plan.EvaluationSetId)) + ".json");
        try
        {
            await using var claim = new FileStream(claimPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await JsonSerializer.SerializeAsync(claim, new
            {
                plan.EvaluationSetId,
                campaignId,
                validation.PatchHash,
                claimedAt = DateTimeOffset.UtcNow
            }, HarnessBundleRules.Json, ct).ConfigureAwait(false);
        }
        catch (IOException) when (File.Exists(claimPath))
        {
            return FailedComparison($"Validation holdout set '{plan.EvaluationSetId}' has already been consumed.");
        }

        var baseVal = await evaluator.EvaluateAsync(new(campaignId, "validation", "baseline", baselineDir, valTasks), ct).ConfigureAwait(false);
        var candVal = await evaluator.EvaluateAsync(new(campaignId, "validation", "candidate", candidateDir, valTasks), ct).ConfigureAwait(false);
        if (!TrySummarizePair("validation", valTasks, baseVal, candVal, gates, requireGain: false, out var val, out var valErr))
        {
            return new MetaBehaviorComparison(false, dev.BaseQuality, dev.CandQuality, val.BaseQuality, val.CandQuality,
                dev.DurationRatio, dev.TokenRatio, val.DurationRatio, val.TokenRatio, valErr!);
        }

        return new MetaBehaviorComparison(
            true,
            dev.BaseQuality,
            dev.CandQuality,
            val.BaseQuality,
            val.CandQuality,
            dev.DurationRatio,
            dev.TokenRatio,
            val.DurationRatio,
            val.TokenRatio,
            $"Development quality {dev.BaseQuality:F3} -> {dev.CandQuality:F3}; holdout {val.BaseQuality:F3} -> {val.CandQuality:F3} with zero regressions.");
    }

    private static Task RecordReflectionAsync(
        HarnessReflectionLedger? ledger,
        string scopeKey,
        string campaignId,
        string hypothesis,
        string stage,
        bool succeeded,
        string summary,
        CancellationToken ct)
    {
        if (ledger is null) return Task.CompletedTask;
        return ledger.RecordAsync(new HarnessReflectionEntry(
            Guid.NewGuid().ToString("N"),
            scopeKey,
            campaignId,
            hypothesis,
            stage,
            succeeded,
            summary,
            succeeded ? [] : [$"Avoid repeating failed Meta hypothesis: {hypothesis}"],
            DateTimeOffset.UtcNow), ct);
    }

    private async Task<MetaBehaviorComparison> EvaluateBehaviorAsync(
        string campaignId,
        SdkPatchValidationResult validation,
        MetaBehaviorPlan plan,
        IMetaBehaviorEvaluator evaluator,
        CancellationToken ct)
    {
        var gates = plan.Gates ?? new HarnessPromotionPolicy();
        var baselineDir = Path.Combine(validation.Directory, "baseline");
        var candidateDir = Path.Combine(validation.Directory, "candidate");
        if (!Directory.Exists(baselineDir) || !Directory.Exists(candidateDir))
            return FailedComparison("Validated baseline/candidate clone directories are missing.");

        var devTasks = Array.AsReadOnly(plan.DevelopmentTasks.ToArray());
        var valTasks = Array.AsReadOnly(plan.ValidationTasks.ToArray());

        var baseDev = await evaluator.EvaluateAsync(new(campaignId, "development", "baseline", baselineDir, devTasks), ct).ConfigureAwait(false);
        var candDev = await evaluator.EvaluateAsync(new(campaignId, "development", "candidate", candidateDir, devTasks), ct).ConfigureAwait(false);
        if (!TrySummarizePair("development", devTasks, baseDev, candDev, gates, requireGain: true, out var dev, out var devErr))
            return FailedComparison(devErr!);

        // Claim the one-use validation holdout persistently only after development gates pass.
        var holdoutDir = Path.Combine(_root, "holdouts");
        Directory.CreateDirectory(holdoutDir);
        var claimPath = Path.Combine(holdoutDir, HarnessFiles.Hash(Encoding.UTF8.GetBytes(plan.EvaluationSetId)) + ".json");
        try
        {
            await using var claim = new FileStream(claimPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await JsonSerializer.SerializeAsync(claim, new
            {
                plan.EvaluationSetId,
                campaignId,
                validation.PatchHash,
                claimedAt = DateTimeOffset.UtcNow
            }, HarnessBundleRules.Json, ct).ConfigureAwait(false);
        }
        catch (IOException) when (File.Exists(claimPath))
        {
            return FailedComparison($"Validation holdout set '{plan.EvaluationSetId}' has already been consumed.");
        }

        var baseVal = await evaluator.EvaluateAsync(new(campaignId, "validation", "baseline", baselineDir, valTasks), ct).ConfigureAwait(false);
        var candVal = await evaluator.EvaluateAsync(new(campaignId, "validation", "candidate", candidateDir, valTasks), ct).ConfigureAwait(false);
        if (!TrySummarizePair("validation", valTasks, baseVal, candVal, gates, requireGain: false, out var val, out var valErr))
        {
            return new MetaBehaviorComparison(false, dev.BaseQuality, dev.CandQuality, val.BaseQuality, val.CandQuality,
                dev.DurationRatio, dev.TokenRatio, val.DurationRatio, val.TokenRatio, valErr!);
        }

        return new MetaBehaviorComparison(
            true,
            dev.BaseQuality,
            dev.CandQuality,
            val.BaseQuality,
            val.CandQuality,
            dev.DurationRatio,
            dev.TokenRatio,
            val.DurationRatio,
            val.TokenRatio,
            $"Development quality {dev.BaseQuality:F3} -> {dev.CandQuality:F3}; holdout {val.BaseQuality:F3} -> {val.CandQuality:F3} with zero regressions.");
    }

    private readonly record struct PairSummary(decimal BaseQuality, decimal CandQuality, decimal DurationRatio, decimal TokenRatio);

    private static bool TrySummarizePair(
        string phase,
        IReadOnlyList<HarnessEvaluationTask> tasks,
        MetaBehaviorEvaluationResult baseline,
        MetaBehaviorEvaluationResult candidate,
        HarnessPromotionPolicy gates,
        bool requireGain,
        out PairSummary summary,
        out string? error)
    {
        summary = default;
        error = null;
        if (baseline?.Evaluations is null || candidate?.Evaluations is null ||
            baseline.Evaluations.Count != tasks.Count || candidate.Evaluations.Count != tasks.Count)
        {
            error = $"Incomplete {phase} evaluation count.";
            return false;
        }

        decimal baseQuality = 0, candQuality = 0, baseSec = 0, candSec = 0;
        long baseTok = 0, candTok = 0;
        decimal baseCost = 0, candCost = 0;
        for (var i = 0; i < tasks.Count; i++)
        {
            var b = baseline.Evaluations[i];
            var c = candidate.Evaluations[i];
            if (b is null || c is null || !b.Completed || !c.Completed || b.Metrics is null || c.Metrics is null ||
                b.Metrics.ElapsedSeconds < 0 || c.Metrics.ElapsedSeconds < 0 ||
                b.Metrics.Usage.Tokens is not > 0 || c.Metrics.Usage.Tokens is not > 0)
            {
                error = $"Incomplete or unmeasured {phase} evaluation on task '{tasks[i].Id}'.";
                return false;
            }
            if (gates.RequireCostMetrics && (b.Metrics.Usage.Cost is null or < 0 || c.Metrics.Usage.Cost is null or < 0))
            {
                error = $"Missing cost metric in {phase} on task '{tasks[i].Id}'.";
                return false;
            }
            if (b.Passed && !c.Passed)
            {
                error = $"Task regression in {phase} on '{tasks[i].Id}'.";
                return false;
            }
            foreach (var check in b.Checks.Where(x => x.Passed))
            {
                if (!c.Checks.Any(x => x.Name == check.Name && x.Passed))
                {
                    error = $"Check regression in {phase} on '{tasks[i].Id}' check '{check.Name}'.";
                    return false;
                }
            }
            baseQuality += b.Metrics.Quality;
            candQuality += c.Metrics.Quality;
            baseSec += b.Metrics.ElapsedSeconds;
            candSec += c.Metrics.ElapsedSeconds;
            baseTok = checked(baseTok + b.Metrics.Usage.Tokens.Value);
            candTok = checked(candTok + c.Metrics.Usage.Tokens.Value);
            if (gates.RequireCostMetrics)
            {
                baseCost += b.Metrics.Usage.Cost!.Value;
                candCost += c.Metrics.Usage.Cost!.Value;
            }
        }

        var avgBase = baseQuality / tasks.Count;
        var avgCand = candQuality / tasks.Count;
        var durRatio = baseSec > 0 ? candSec / baseSec : (candSec == 0 ? 1m : decimal.MaxValue);
        var tokRatio = baseTok > 0 ? (decimal)candTok / baseTok : 1m;
        summary = new(avgBase, avgCand, durRatio, tokRatio);

        if (requireGain && avgCand - avgBase < gates.MinimumDevelopmentQualityGain)
        {
            error = $"Development quality gain {avgCand - avgBase:F3} below required {gates.MinimumDevelopmentQualityGain:F3}.";
            return false;
        }
        if (!requireGain && avgCand < avgBase)
        {
            error = $"Validation quality regressed ({avgBase:F3} -> {avgCand:F3}).";
            return false;
        }
        if (durRatio > gates.MaximumDurationRatio)
        {
            error = $"{phase} duration ratio {durRatio:F3}x exceeds limit {gates.MaximumDurationRatio:F3}x.";
            return false;
        }
        if (tokRatio > gates.MaximumTokenRatio)
        {
            error = $"{phase} token ratio {tokRatio:F3}x exceeds limit {gates.MaximumTokenRatio:F3}x.";
            return false;
        }
        if (gates.RequireCostMetrics && baseCost > 0 && candCost / baseCost > gates.MaximumCostRatio)
        {
            error = $"{phase} cost ratio {candCost / baseCost:F3}x exceeds limit {gates.MaximumCostRatio:F3}x.";
            return false;
        }
        return true;
    }

    private static MetaBehaviorComparison FailedComparison(string reason) =>
        new(false, 0, 0, 0, 0, 0, 0, 0, 0, reason);

    private static void ValidateBehaviorPlan(MetaBehaviorPlan plan)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plan.EvaluationSetId);
        if (plan.DevelopmentTasks is null || plan.ValidationTasks is null ||
            plan.DevelopmentTasks.Count < 1 || plan.ValidationTasks.Count < 1)
            throw new ArgumentException("Require at least one development task and one validation task.");
        var devIds = plan.DevelopmentTasks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var valIds = plan.ValidationTasks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        if (devIds.Count != plan.DevelopmentTasks.Count || valIds.Count != plan.ValidationTasks.Count || devIds.Overlaps(valIds))
            throw new ArgumentException("Development and validation task IDs must be unique and disjoint.");
    }

    private static MetaPullRequestDraft BuildDraft(
        string campaignId,
        AgenticPatchResult agentic,
        SdkPatchValidationResult validation,
        MetaBehaviorComparison? behavior)
    {
        var hypothesis = string.IsNullOrWhiteSpace(agentic.Hypothesis) ? $"Meta harness repair ({campaignId})" : agentic.Hypothesis;
        var title = $"Auto Harness ({campaignId}): " + (hypothesis.Length <= 72 ? hypothesis : hypothesis[..72]);
        var sb = new StringBuilder();
        sb.AppendLine($"# Auto Harness Meta Change: {campaignId}");
        sb.AppendLine();
        sb.AppendLine($"- **Base commit**: `{validation.BaseCommit}`");
        sb.AppendLine($"- **Patch SHA-256**: `{validation.PatchHash}`");
        sb.AppendLine($"- **Hypothesis**: {hypothesis}");
        sb.AppendLine($"- **Agentic usage**: {agentic.Usage.Tokens} tokens across {agentic.ModelRequests} model request(s) and {agentic.CheckRuns} workspace check run(s)");
        sb.AppendLine();
        sb.AppendLine("## Two-Clone Repository Checks");
        foreach (var check in validation.Checks)
            sb.AppendLine($"- `{check.Phase}/{check.Name}`: exit={check.ExitCode}, timedOut={check.TimedOut}, elapsed={check.ElapsedSeconds:F2}s");
        if (behavior is not null)
        {
            sb.AppendLine();
            sb.AppendLine("## Paired Real-Behavior Evaluation");
            sb.AppendLine($"- **Development quality**: {behavior.BaselineDevelopmentQuality:F3} -> {behavior.CandidateDevelopmentQuality:F3} (duration {behavior.DevelopmentDurationRatio:F3}x, tokens {behavior.DevelopmentTokenRatio:F3}x)");
            sb.AppendLine($"- **One-use holdout quality**: {behavior.BaselineValidationQuality:F3} -> {behavior.CandidateValidationQuality:F3} (duration {behavior.ValidationDurationRatio:F3}x, tokens {behavior.ValidationTokenRatio:F3}x)");
            sb.AppendLine($"- **Verdict**: {behavior.Reason}");
        }
        sb.AppendLine();
        sb.AppendLine("> Generated from verified repository checks and paired evaluation records. Human code review is required before merging.");
        return new MetaPullRequestDraft(title, sb.ToString(), validation.PatchHash, validation.BaseCommit, validation, behavior);
    }
}

/// <summary>Local Meta PR draft delivery adapter. Persists diff, verification logs, behavior report, and pull-request.md without remote pushes.</summary>
public sealed class LocalMetaDraftDelivery(string root) : IMetaPatchDelivery
{
    public async Task<Uri?> DeliverAsync(MetaPullRequestDraft draft, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.Validation.Outcome != SdkPatchValidationOutcome.ReviewReady || !draft.Validation.ImprovementObserved)
            throw new InvalidDataException("Meta patch has not passed repository validation.");
        if (draft.Behavior is { Passed: false })
            throw new InvalidDataException("Meta patch did not pass paired behavior evaluation.");

        var outDir = Path.Combine(Path.GetFullPath(root), draft.PatchHash[..16].ToLowerInvariant());
        Directory.CreateDirectory(outDir);
        var diffPath = Path.Combine(draft.Validation.Directory, "candidate.diff");
        var diffBytes = await File.ReadAllBytesAsync(diffPath, ct).ConfigureAwait(false);
        if (HarnessFiles.Hash(diffBytes) != draft.PatchHash)
            throw new InvalidDataException("Patch changed after verification.");

        await File.WriteAllBytesAsync(Path.Combine(outDir, "candidate.diff"), diffBytes, ct).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(outDir, "pull-request.md"), draft.Body, new UTF8Encoding(false), ct).ConfigureAwait(false);
        await HarnessFiles.Publish(Path.Combine(outDir, "validation.json"), draft.Validation, ct).ConfigureAwait(false);
        if (draft.Behavior is not null)
            await HarnessFiles.Publish(Path.Combine(outDir, "behavior.json"), draft.Behavior, ct).ConfigureAwait(false);
        await HarnessFiles.Publish(Path.Combine(outDir, "delivery.json"), new
        {
            kind = "LocalMetaPullRequestDraft",
            draft.Title,
            draft.BaseCommit,
            draft.PatchHash,
            location = outDir
        }, ct).ConfigureAwait(false);
        return null;
    }
}

/// <summary>Opt-in GitHub Draft PR delivery adapter powered by <see cref="GitHubDraftDelivery"/> using fact-grounded draft content.</summary>
public sealed class GitHubMetaDraftDelivery(
    string repository,
    string githubRepository,
    string baseBranch,
    string approvedBaseCommit,
    string approvedRemoteTip) : IMetaPatchDelivery
{
    public async Task<Uri?> DeliverAsync(MetaPullRequestDraft draft, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.Behavior is { Passed: false })
            throw new InvalidDataException("Meta patch did not pass paired behavior evaluation.");
        var inner = new GitHubDraftDelivery(repository, githubRepository, baseBranch,
            approvedBaseCommit, approvedRemoteTip, draft.Title, draft.Body);
        return await inner.DeliverAsync(draft.Validation, ct).ConfigureAwait(false);
    }
}
