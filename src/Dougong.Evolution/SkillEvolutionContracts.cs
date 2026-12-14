namespace Dougong.Evolution;

/// <summary>A task prompt. Expected answers and executable checks belong only to the host evaluator.</summary>
public sealed record SkillEvolutionTask(string Id, string Prompt);

/// <summary>Whether a successful run activates its verified candidate or only returns it.</summary>
public enum SkillPromotionMode { Automatic, CandidateOnly }

/// <summary>A bounded run on a stable, host-owned evaluation set. Reuse its ID to prevent holdout reuse.</summary>
public sealed record SkillEvolutionPlan(
    string SkillName,
    string EvaluationSetId,
    string EvaluatorId,
    IReadOnlyList<SkillEvolutionTask> DevelopmentTasks,
    IReadOnlyList<SkillEvolutionTask> ValidationTasks)
{
    public int MaximumRounds { get; init; } = 3;
    public int Repeats { get; init; } = 2;
    public int MaximumTaskExecutions { get; init; } = 128;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(10);
    public SkillPromotionMode Promotion { get; init; } = SkillPromotionMode.Automatic;
    public bool AllowShorterTie { get; init; } = true;
    public IReadOnlyList<string> ProtectedFragments { get; init; } = Array.Empty<string>();
}

/// <summary>A fresh execution request with an opaque ID; no baseline/candidate label or expected answer is exposed.</summary>
public sealed record SkillEvaluationRequest(string RunId, string TrialId, SkillEvolutionTask Task,
    SkillVersion? Version, string? SkillMarkdown);

/// <summary>Host-owned behavioral result; incomplete execution is never counted as a failed scored task.</summary>
/// <param name="Completed">Whether execution and all host checks finished.</param>
/// <param name="Passed">Whether the whole task passed.</param>
/// <param name="Feedback">Bounded, task-local feedback. Only development feedback reaches the generator.</param>
/// <param name="EvidenceId">Host reference to the actual run/output/check artifact, required for a completed result.</param>
public sealed record SkillTaskResult(bool Completed, bool Passed, string Feedback, string EvidenceId);

/// <summary>Executes the task in a fresh isolated context and judges behavior using host-owned checks.</summary>
public interface ISkillTaskEvaluator
{
    Task<SkillTaskResult> EvaluateAsync(SkillEvaluationRequest request, CancellationToken cancellationToken);
}

/// <summary>Development failure supplied to a candidate generator; contains no validation material.</summary>
public sealed record SkillDevelopmentFailure(string TaskId, string Prompt, string Feedback, string EvidenceId);

/// <summary>The generator can see only the current Skill, protected fragments and observed development failures.</summary>
public sealed record SkillCandidateRequest(string CurrentMarkdown, IReadOnlyList<string> ProtectedFragments,
    IReadOnlyList<SkillDevelopmentFailure> Failures);

/// <summary>One proposed change with its hypothesis and development failure IDs; it does not activate itself.</summary>
public sealed record SkillCandidateProposal(string Markdown, string Hypothesis, IReadOnlyList<string> FailureTaskIds);

/// <summary>Proposes one change from development evidence, independently of the host evaluator.</summary>
public interface ISkillCandidateGenerator
{
    Task<SkillCandidateProposal> ProposeAsync(SkillCandidateRequest request, CancellationToken cancellationToken);
}

/// <summary>Terminal state of an automatic run.</summary>
public enum SkillEvolutionOutcome
{
    Promoted, ValidatedCandidate, NoImprovement, IncompleteEvaluation, ValidationRejected,
    EvaluationSetAlreadyUsed, ActivationConflict, Cancelled, Failed,
}

/// <summary>An immutable summary. Full per-trial evidence and decisions are persisted in the store run journal.</summary>
public sealed record SkillEvolutionResult(string RunId, SkillEvolutionOutcome Outcome, SkillVersion Original,
    SkillVersion? Candidate, int Rounds, int TaskExecutions, long? ActivatedRevision, string Reason);
