using System.Text.Json;

namespace Dougong.Evolution;

public sealed record HarnessResourceUsage(long? Tokens, decimal? Cost, string Currency);
public sealed record HarnessTaskMetrics(decimal Quality, decimal ElapsedSeconds, HarnessResourceUsage Usage);
public sealed record HarnessTaskEvaluation(bool Completed, bool Passed, IReadOnlyList<HarnessCheckResult> Checks,
    HarnessTaskMetrics? Metrics, string Feedback, string EvidenceId)
{
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal string? RepositoryContract { get; init; }

    /// <summary>Optional host-frozen independent probes, never passed to the optimizer.
    /// When supplied, both versions must replay the same contract at least twice.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<HarnessBehaviorProbe>? BehaviorProbes { get; init; }

    // Kept out of optimizer observations. One bit per private and derived probe, in frozen order.
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal string? ProbePasses { get; init; }

    // Only the project evaluator knows the boundary between private and derived cases.
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal int? PrivateCases { get; init; }
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    internal bool ProbesReplayed { get; init; }

    /// <summary>Bounded host-supplied execution excerpts. Model assertions remain untrusted; never replace checks.</summary>
    public JsonElement? ExecutionEvidence { get; init; }
}
public sealed record HarnessEvaluationTask(string Id, string Prompt);
public sealed record HarnessEvaluationRequest(string RunId, string TrialId, HarnessEvaluationTask Task,
    HarnessBundleVersion Version, HarnessBundle Bundle)
{
    /// <summary>Baseline provenance and call sites discovered by the repository evaluator.
    /// Observation values and independently held-out test inputs are omitted.</summary>
    public RepositoryGenerationEvidence? RepositoryEvidence { get; init; }
}
public interface IHarnessBundleEvaluator
{
    Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest request, CancellationToken cancellationToken);
}
public enum HarnessOptimizationObjective { Quality, ResourceEfficiency }
public sealed record HarnessDevelopmentObservation(string TaskId, string Prompt, string Feedback, IReadOnlyList<HarnessCheckResult> Checks,
    string EvidenceId, bool Passed, HarnessTaskMetrics? Metrics)
{
    public JsonElement? ExecutionEvidence { get; init; }
}
/// <summary>Measured development-only attempt, including rejected candidates. Never contains reserved validation results.</summary>
public sealed record HarnessOptimizationAttempt(int Round, HarnessBundle? Bundle, bool Kept, string Reason,
    IReadOnlyList<HarnessDevelopmentObservation> Observations);
public sealed record HarnessOptimizationRequest(HarnessBundle CurrentBundle, IReadOnlyList<HarnessDevelopmentObservation> Observations, HarnessOptimizationObjective Objective = HarnessOptimizationObjective.Quality)
{
    public IReadOnlyList<HarnessDevelopmentObservation> ProtectedObservations { get; init; } = [];
    /// <summary>Development-only cost and negative-transfer advice, never authorization to skip evaluation.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<HarnessAdvice>? Experience { get; init; }
    public IReadOnlyList<HarnessOptimizationAttempt> PreviousAttempts { get; init; } = [];
}
public sealed record HarnessOptimizationProposal(HarnessBundle Bundle, string Hypothesis, IReadOnlyList<string> SourceTaskIds, HarnessResourceUsage Usage)
{
    /// <summary>Host-owned stable rule for an invalid generator response. Usage remains charged; no candidate is evaluated.</summary>
    public string? RejectionRule { get; init; }
}
public interface IHarnessBundleOptimizer
{
    Task<HarnessOptimizationProposal> ProposeAsync(HarnessOptimizationRequest request, CancellationToken cancellationToken);
}
/// <summary>Same-task behavioral checks and measured quality/cost/time/token limits. Missing required metrics fail closed.</summary>
public sealed record HarnessPromotionPolicy
{
    public decimal MinimumDevelopmentQualityGain { get; init; } = 0.01m;
    public decimal MinimumResourceReduction { get; init; } = 0.05m;
    public decimal MaximumDurationRatio { get; init; } = 1.25m;
    public decimal MaximumTokenRatio { get; init; } = 1.25m;
    public decimal MaximumCostRatio { get; init; } = 1.10m;
    public bool RequireCostMetrics { get; init; } = true;
}
public enum HarnessPromotionMode { Automatic, CandidateOnly }
public sealed record HarnessEvolutionPlan(string BundleName, string EvaluationSetId, string EvaluatorId,
    IReadOnlyList<HarnessEvaluationTask> DevelopmentTasks, IReadOnlyList<HarnessEvaluationTask> ValidationTasks)
{
    public string? Goal { get; init; }
    /// <summary>Host-owned stable identities for individual holdout evidence; prevents reuse in partially overlapping sets within this store.</summary>
    public IReadOnlyList<string>? ValidationEvidenceIds { get; init; }
    /// <summary>Optional domain per task. Requires disjoint development and validation domains,
    /// one-use evidence IDs, and complete candidate success within each validation domain.</summary>
    public IReadOnlyDictionary<string,string>? TaskDomains { get; init; }
    public HarnessOptimizationObjective Objective { get; init; } = HarnessOptimizationObjective.Quality;
    public IReadOnlyList<string>? AllowedToolIds { get; init; }
    public int MaximumRounds { get; init; } = 3;
    public int Repeats { get; init; } = 2;
    public int MaximumTaskExecutions { get; init; } = 128;
    public long? MaximumCampaignTokens { get; init; } = 100_000;
    public decimal? MaximumCampaignCost { get; init; } = 1;
    public string Currency { get; init; } = "USD";
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(10);
    public HarnessPromotionMode Promotion { get; init; } = HarnessPromotionMode.Automatic;
    public HarnessPromotionPolicy Gates { get; init; } = new();
}
public enum HarnessEvolutionOutcome { Promoted, ValidatedCandidate, NoImprovement, IncompleteEvaluation,
    ValidationRejected, EvaluationSetAlreadyUsed, ActivationConflict, BudgetExceeded, Cancelled, Failed }
public sealed record HarnessEvolutionResult(string RunId, HarnessEvolutionOutcome Outcome, HarnessBundleVersion Original,
    HarnessBundleVersion? Candidate, int TaskExecutions, int Rounds, long KnownTokens, decimal KnownCost, string Reason);

/// <summary>Applies inert application proposals to a bundle in memory; validation/activation must still follow.</summary>
public static class HarnessBundleCompiler
{
    public static HarnessBundle Apply(HarnessBundle current, HarnessChangeProposal proposal)
    {
        current = HarnessBundleRules.Freeze(current); ArgumentNullException.ThrowIfNull(proposal);
        if (proposal.Changes is null || proposal.Changes.Count is < 1 or > 16 || proposal.Changes.Any(c => c is null) || proposal.Changes.Select(c => (c.Kind, c.Target)).Distinct().Count() != proposal.Changes.Count)
            throw new InvalidDataException("Invalid application proposal.");
        var replacements = proposal.Changes.ToDictionary(c => (c.Kind, c.Target));
        return HarnessBundleRules.Freeze(new(current.Name, current.Assets.Where(a => !replacements.ContainsKey((a.Kind, a.Target))).Concat(proposal.Changes).ToArray()));
    }
}

/// <summary>Bridges a feedback work item's evidence-backed application proposal into the measured evolution loop.</summary>
public sealed class ApplicationProposalOptimizer : IHarnessBundleOptimizer
{
    private readonly HarnessChangeProposal _proposal;
    private readonly string _currency;
    public ApplicationProposalOptimizer(HarnessEvidence evidence, HarnessChangeProposal proposal, string currency = "USD")
    {
        ArgumentNullException.ThrowIfNull(evidence); ArgumentNullException.ThrowIfNull(proposal);
        if (!evidence.Complete || evidence.RequiresReconciliation || proposal.EvidenceSequences is null || proposal.EvidenceSequences.Count == 0
            || proposal.EvidenceSequences.Any(s => !evidence.Records.Any(r => r.Sequence == s))) throw new InvalidDataException("Proposal lacks complete source evidence.");
        ArgumentException.ThrowIfNullOrWhiteSpace(currency); _currency = currency;
        _proposal = proposal with { Changes = Array.AsReadOnly(proposal.Changes.ToArray()), EvidenceSequences = Array.AsReadOnly(proposal.EvidenceSequences.ToArray()) };
    }
    public Task<HarnessOptimizationProposal> ProposeAsync(HarnessOptimizationRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new HarnessOptimizationProposal(HarnessBundleCompiler.Apply(request.CurrentBundle, _proposal), _proposal.Hypothesis,
            request.Observations.Select(f => f.TaskId).Distinct().ToArray(), new(0, 0, _currency)));
    }
}
