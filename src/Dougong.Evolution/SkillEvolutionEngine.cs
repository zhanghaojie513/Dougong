using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>
/// Bounded generate/evaluate/keep loop with a one-use validation set and optional automatic CAS activation.
/// The host evaluator owns real execution, isolation and objective checks; model prose is not a promotion score.
/// </summary>
public sealed class SkillEvolutionEngine
{
    private readonly SkillVersionStore _store;
    private readonly ISkillCandidateGenerator _generator;
    private readonly ISkillTaskEvaluator _evaluator;
    private sealed record Trial(string TrialId, string TaskId, int Repeat, SkillVersion? Version, SkillTaskResult Result);
    private sealed record Round(int Number, SkillVersion? Candidate, string Hypothesis, bool Kept, string Reason);
    private static readonly Regex Header = new(@"\A\s*---[ \t]*\n(?<header>[\s\S]*?)\n---[ \t]*(?:\n|\z)", RegexOptions.CultureInvariant);
    private static readonly Regex Resources = new(@"(?:references|scripts|assets)/[A-Za-z0-9_./-]+", RegexOptions.CultureInvariant);

    public SkillEvolutionEngine(SkillVersionStore store, ISkillCandidateGenerator generator, ISkillTaskEvaluator evaluator)
    {
        ArgumentNullException.ThrowIfNull(store); ArgumentNullException.ThrowIfNull(generator); ArgumentNullException.ThrowIfNull(evaluator);
        _store = store; _generator = generator; _evaluator = evaluator;
    }

    public async Task<SkillEvolutionResult> RunAsync(SkillEvolutionPlan plan, CancellationToken cancellationToken = default)
    {
        plan = Freeze(plan);
        var active = await _store.GetActiveAsync(plan.SkillName, cancellationToken) ?? throw new InvalidOperationException("Activate an initial Skill before starting evolution.");
        var originalText = await _store.ReadMarkdownAsync(active.Version, cancellationToken);
        if (Encoding.UTF8.GetByteCount(originalText) > 32768) throw new ArgumentException("Automatic evolution currently supports SKILL.md up to 32 KiB.", nameof(plan));
        if (!Header.Match(Normalize(originalText)).Success) throw new ArgumentException("Evolution requires a closed frontmatter header.", nameof(plan));
        if (plan.ProtectedFragments.Any(s => !originalText.Contains(s, StringComparison.Ordinal))) throw new ArgumentException("Protected text must exist in the initial Skill.", nameof(plan));
        var runId = _store.CreateEvolutionRun();
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(plan)));
        var trials = new List<Trial>(); var rounds = new List<Round>();
        int executions = 0;
        SkillVersion best = active.Version;
        string bestText = originalText;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); deadline.CancelAfter(plan.Timeout);
        var ct = deadline.Token;
        Task Journal(string stage, SkillEvolutionResult? result = null) => _store.WriteEvolutionJournalAsync(runId,
            new { schema = 1, runId, planHash = fingerprint, plan, originalActivation = active, stage, executions, trials, rounds, result });
        async Task<SkillEvolutionResult> Finish(SkillEvolutionOutcome outcome, string reason, long? revision = null)
        {
            var result = new SkillEvolutionResult(runId, outcome, active.Version, best == active.Version ? null : best, rounds.Count, executions, revision, reason);
            try { await Journal("finished", result); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { result = result with { Reason = result.Reason + " Final journal unavailable: " + ex.GetType().Name }; }
            return result;
        }
        async Task<List<Trial>> Evaluate(IReadOnlyList<SkillEvolutionTask> tasks, SkillVersion? version, string? markdown, string stage, int repeat)
        {
            var batch = new List<Trial>();
            foreach (var task in tasks)
            {
                ct.ThrowIfCancellationRequested();
                if (++executions > plan.MaximumTaskExecutions) throw new InvalidOperationException("Task execution budget exceeded.");
                var id = Guid.NewGuid().ToString("N");
                await Journal(stage + ":starting:" + id);
                var result = await _evaluator.EvaluateAsync(new(runId, id, task, version, markdown), ct).WaitAsync(ct);
                if (result is null) throw new InvalidDataException("Evaluator returned no result.");
                if (result.Completed && string.IsNullOrWhiteSpace(result.EvidenceId)) throw new InvalidDataException("Completed evaluations require host evidence.");
                result = result with { Feedback = Limit(result.Feedback, 4096), EvidenceId = Limit(result.EvidenceId, 1024) };
                var trial = new Trial(id, task.Id, repeat, version, result); trials.Add(trial); batch.Add(trial);
                await Journal(stage + ":completed:" + id);
            }
            return batch;
        }
        async Task<List<Trial>> Baseline(IReadOnlyList<SkillEvolutionTask> tasks, SkillVersion? version, string? markdown, string stage)
        {
            var results = new List<Trial>();
            for (int n = 1; n <= plan.Repeats; n++) results.AddRange(await Evaluate(tasks, version, markdown, stage, n));
            return results;
        }
        try
        {
            await Journal("started");
            if (_store.ValidationSetUsed(plan.SkillName, plan.EvaluationSetId))
                return await Finish(SkillEvolutionOutcome.EvaluationSetAlreadyUsed, "This validation set was already claimed. Use a genuinely new host-owned set, not a renamed retry.");
            var bare = await Baseline(plan.DevelopmentTasks, null, null, "bare-development");
            var bestDev = await Baseline(plan.DevelopmentTasks, best, bestText, "original-development");
            if (!Complete(bare) || !Complete(bestDev)) return await Finish(SkillEvolutionOutcome.IncompleteEvaluation, "Baseline execution was incomplete; no candidate generated.");
            int rejected = 0;
            for (int round = 1; round <= plan.MaximumRounds; round++)
            {
                ct.ThrowIfCancellationRequested();
                var failed = bestDev.Where(t => !t.Result.Passed).ToArray();
                if (failed.Length == 0) break; // Avoid optimizing a solved development set by rewriting prose.
                var failures = failed.Select(t => new SkillDevelopmentFailure(t.TaskId,
                    plan.DevelopmentTasks.Single(x => x.Id == t.TaskId).Prompt, t.Result.Feedback, t.Result.EvidenceId)).ToArray();
                var request = new SkillCandidateRequest(bestText, plan.ProtectedFragments, Array.AsReadOnly(failures));
                await Journal("generating:" + round);
                SkillCandidateProposal proposal;
                SkillVersion candidate;
                try
                {
                    proposal = await _generator.ProposeAsync(request, ct).WaitAsync(ct);
                    ValidateProposal(proposal, originalText, bestText, plan.ProtectedFragments, failed.Select(t => t.TaskId).ToHashSet(StringComparer.Ordinal));
                    candidate = await _store.ImportAsync(proposal.Markdown, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    rounds.Add(new(round, null, "", false, "Invalid proposal: " + ex.GetType().Name)); await Journal("proposal-rejected");
                    if (++rejected >= 2) break; continue;
                }
                if (candidate == best)
                {
                    rounds.Add(new(round, candidate, Limit(proposal.Hypothesis, 2048), false, "Unchanged candidate")); await Journal("proposal-rejected");
                    if (++rejected >= 2) break; continue;
                }
                var candidateDev = new List<Trial>();
                // New contexts for every task/repeat. Alternate candidate task order, never share executor history.
                for (int n = 1; n <= plan.Repeats; n++)
                {
                    var order = n % 2 == 1 ? plan.DevelopmentTasks : Array.AsReadOnly(plan.DevelopmentTasks.Reverse().ToArray());
                    candidateDev.AddRange(await Evaluate(order, candidate, proposal.Markdown, "candidate-development:" + round, n));
                }
                var keep = Complete(candidateDev) && NoRegression(bestDev, candidateDev) && NoRegression(bare, candidateDev)
                    && (Passed(candidateDev) > Passed(bestDev) || plan.AllowShorterTie && candidate.ByteLength < best.ByteLength && Passed(candidateDev) == Passed(bestDev));
                rounds.Add(new(round, candidate, Limit(proposal.Hypothesis, 2048), keep,
                    keep ? "Behavior improved without regression, or shorter tied behavior" : "Incomplete, regressed, or no measured gain"));
                await Journal(keep ? "candidate-kept" : "candidate-rejected");
                if (keep) { best = candidate; bestText = proposal.Markdown; bestDev = candidateDev; rejected = 0; }
                else if (++rejected >= 2) break;
            }
            if (best == active.Version) return await Finish(SkillEvolutionOutcome.NoImprovement, "No candidate earned validation; active version retained.");
            if (!await _store.ClaimValidationAsync(plan.SkillName, plan.EvaluationSetId, runId, fingerprint, ct))
                return await Finish(SkillEvolutionOutcome.EvaluationSetAlreadyUsed, "Another run already claimed this validation set.");
            await Journal("validation-claimed");
            var originalValidation = new List<Trial>(); var candidateValidation = new List<Trial>();
            for (int n = 1; n <= plan.Repeats; n++)
            {
                if (n % 2 == 1)
                {
                    originalValidation.AddRange(await Evaluate(plan.ValidationTasks, active.Version, originalText, "original-validation", n));
                    candidateValidation.AddRange(await Evaluate(plan.ValidationTasks, best, bestText, "candidate-validation", n));
                }
                else
                {
                    candidateValidation.AddRange(await Evaluate(plan.ValidationTasks, best, bestText, "candidate-validation", n));
                    originalValidation.AddRange(await Evaluate(plan.ValidationTasks, active.Version, originalText, "original-validation", n));
                }
            }
            if (!Complete(originalValidation) || !Complete(candidateValidation))
                return await Finish(SkillEvolutionOutcome.IncompleteEvaluation, "Validation incomplete; the set stays consumed and no version is activated.");
            if (!NoRegression(originalValidation, candidateValidation))
                return await Finish(SkillEvolutionOutcome.ValidationRejected, "Independent validation regressed; active version retained.");
            if (plan.Promotion == SkillPromotionMode.CandidateOnly)
                return await Finish(SkillEvolutionOutcome.ValidatedCandidate, "Validation passed; host requested candidate-only mode.");
            // Do not accept a cancelled run or silently replace a concurrent manual/operator decision.
            ct.ThrowIfCancellationRequested();
            SkillActivation promoted;
            try { promoted = await _store.ActivateAsync(best, active.Revision, "Automatic evolution " + runId + ": host behavioral gates passed", ct); }
            catch (InvalidOperationException) { return await Finish(SkillEvolutionOutcome.ActivationConflict, "Active revision changed; no automatic retry or overwrite."); }
            return await Finish(SkillEvolutionOutcome.Promoted, "Development gain and one-use validation passed; active pointer switched atomically.", promoted.Revision);
        }
        catch (OperationCanceledException) { return await Finish(SkillEvolutionOutcome.Cancelled, "Run cancelled or deadline exceeded; no unfinished evaluation is promoted."); }
        catch (Exception ex) { return await Finish(SkillEvolutionOutcome.Failed, "Run failed: " + ex.GetType().Name); }
    }

    private static bool Complete(IEnumerable<Trial> trials) => trials.All(t => t.Result.Completed);
    private static int Passed(IEnumerable<Trial> trials) => trials.Count(t => t.Result.Passed);
    private static bool NoRegression(IReadOnlyList<Trial> baseline, IReadOnlyList<Trial> candidate) => baseline.All(a =>
        !a.Result.Passed || candidate.Single(b => b.TaskId == a.TaskId && b.Repeat == a.Repeat).Result.Passed);
    private static string Normalize(string markdown) => markdown.TrimStart('\uFEFF').Replace("\r\n", "\n", StringComparison.Ordinal);
    private static string Limit(string? text, int maximum) => text is null ? "" : text[..Math.Min(text.Length, maximum)];
    private static void ValidateProposal(SkillCandidateProposal proposal, string original, string current, IReadOnlyList<string> protectedText, HashSet<string> failures)
    {
        if (proposal is null || string.IsNullOrWhiteSpace(proposal.Markdown) || Encoding.UTF8.GetByteCount(proposal.Markdown) > 32768
            || string.IsNullOrWhiteSpace(proposal.Hypothesis) || proposal.FailureTaskIds is null || proposal.FailureTaskIds.Count == 0
            || proposal.FailureTaskIds.Any(id => !failures.Contains(id))) throw new InvalidDataException("Proposal lacks bounded failure-grounded content.");
        var header = Header.Match(Normalize(proposal.Markdown));
        if (!header.Success || header.Groups["header"].Value != Header.Match(Normalize(original)).Groups["header"].Value
            || protectedText.Any(s => !proposal.Markdown.Contains(s, StringComparison.Ordinal)))
            throw new InvalidDataException("Proposal changed protected identity, routing or text.");
        var resources = Resources.Matches(current).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        if (Resources.Matches(proposal.Markdown).Any(m => !resources.Contains(m.Value))) throw new InvalidDataException("New external Skill resources are not supported.");
    }
    private static SkillEvolutionPlan Freeze(SkillEvolutionPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(plan.SkillName); ArgumentException.ThrowIfNullOrWhiteSpace(plan.EvaluationSetId); ArgumentException.ThrowIfNullOrWhiteSpace(plan.EvaluatorId);
        if (plan.EvaluationSetId.Length > 256 || plan.EvaluatorId.Length > 256 || plan.MaximumRounds is < 1 or > 3 || plan.Repeats is < 1 or > 3
            || plan.MaximumTaskExecutions is < 1 or > 512 || plan.Timeout <= TimeSpan.Zero || plan.Timeout > TimeSpan.FromHours(1)
            || !Enum.IsDefined(plan.Promotion)) throw new ArgumentException("Invalid evolution budget or policy.", nameof(plan));
        ArgumentNullException.ThrowIfNull(plan.DevelopmentTasks); ArgumentNullException.ThrowIfNull(plan.ValidationTasks); ArgumentNullException.ThrowIfNull(plan.ProtectedFragments);
        var dev = plan.DevelopmentTasks.ToArray(); var validation = plan.ValidationTasks.ToArray();
        if (dev.Length is < 2 or > 16 || validation.Length is < 2 or > 16 || dev.Concat(validation).Any(t => t is null || string.IsNullOrWhiteSpace(t.Id) || t.Id.Length > 256 || string.IsNullOrWhiteSpace(t.Prompt) || t.Prompt.Length > 16384)
            || dev.Concat(validation).Select(t => t.Id).Distinct(StringComparer.Ordinal).Count() != dev.Length + validation.Length
            || plan.ProtectedFragments.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 16384)) throw new ArgumentException("Require disjoint development/validation task IDs and bounded prompts.", nameof(plan));
        var maximum = plan.Repeats * ((2 + plan.MaximumRounds) * dev.Length + 2 * validation.Length);
        if (maximum > plan.MaximumTaskExecutions) throw new ArgumentException("Declared plan exceeds the task execution budget before any work starts.", nameof(plan));
        return plan with { DevelopmentTasks = Array.AsReadOnly(dev), ValidationTasks = Array.AsReadOnly(validation), ProtectedFragments = Array.AsReadOnly(plan.ProtectedFragments.ToArray()) };
    }
}
