using System.Text.Json;

namespace Dougong.Evolution;

/// <summary>Whole-bundle, development-only optimization with one-use validation and unified promotion gates.</summary>
public sealed class HarnessEvolutionEngine(HarnessBundleStore store, IHarnessBundleOptimizer optimizer, IHarnessBundleEvaluator evaluator)
{
    private sealed record Trial(string Id, string TaskId, int Repeat, HarnessBundleVersion Version, HarnessTaskEvaluation Result);
    private sealed record Round(int Number, HarnessBundleVersion? Version, bool Kept, string Hypothesis, string Reason);
    private sealed class BudgetException(string reason) : Exception(reason);
    public async Task<HarnessEvolutionResult> RunAsync(HarnessEvolutionPlan plan, CancellationToken cancellationToken = default)
        => await RunCoreAsync(plan,null,cancellationToken);

    /// <summary>Pair two previously validated frozen versions on new domains. Never generates or activates.</summary>
    public async Task<HarnessEvolutionResult> EvaluateTransferAsync(string sourceRunId, string developmentDomain,
        string setId, string evaluatorId, IReadOnlyList<HarnessEvaluationTask> tasks, IReadOnlyList<string> evidenceIds,
        IReadOnlyDictionary<string,string> validationDomains, CancellationToken ct=default)
    {
        var journal=await store.ReadRunJournalAsync(sourceRunId,ct);
        var prior=journal.GetProperty("result").Deserialize<HarnessEvolutionResult>(HarnessBundleRules.Json);
        if (prior?.RunId!=sourceRunId || prior?.Candidate==null ||
            prior.Outcome is not (HarnessEvolutionOutcome.ValidatedCandidate or HarnessEvolutionOutcome.Promoted))
            throw new InvalidOperationException("Transfer requires a validated parent campaign.");
        var plan=journal.GetProperty("plan").Deserialize<HarnessEvolutionPlan>(HarnessBundleRules.Json)!;
        if (journal.TryGetProperty("parentRun",out var parent) && parent.ValueKind==JsonValueKind.String)
            throw new InvalidOperationException("Use the original optimization as parent.");
        var domains=new Dictionary<string,string>(validationDomains,StringComparer.Ordinal);
        var old=plan.DevelopmentTasks.Concat(plan.ValidationTasks).ToArray();
        if (tasks.Any(t=>old.Any(o=>o.Id==t.Id || o.Prompt==t.Prompt)) ||
            plan.TaskDomains!=null && validationDomains.Values.Intersect(plan.TaskDomains.Values).Any())
            throw new InvalidDataException("Transfer domains and tasks must be fresh.");
        foreach(var task in plan.DevelopmentTasks) domains.Add(task.Id,developmentDomain);
        return await RunCoreAsync(plan with
        {
            EvaluationSetId=setId, EvaluatorId=evaluatorId, ValidationTasks=tasks, ValidationEvidenceIds=evidenceIds,
            TaskDomains=domains, Promotion=HarnessPromotionMode.CandidateOnly
        },prior,ct);
    }

    private async Task<HarnessEvolutionResult> RunCoreAsync(HarnessEvolutionPlan plan,
        HarnessEvolutionResult? source,CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store); ArgumentNullException.ThrowIfNull(optimizer); ArgumentNullException.ThrowIfNull(evaluator);
        plan = Freeze(plan,source!=null);
        var active = await store.GetActiveAsync(plan.BundleName, cancellationToken) ?? throw new InvalidOperationException("Activate an initial bundle first.");
        var baselineVersion = source?.Original ?? active.Version;
        var original = await store.ReadAsync(baselineVersion, cancellationToken);
        var required = HarnessBundleRules.Policy<HarnessCompletionPolicy>(original, HarnessAssetKind.CompletionCheck).RequiredChecks;
        var best = source?.Candidate ?? active.Version;
        var bestBundle = source==null ? original : await store.ReadAsync(best,cancellationToken);
        var attempts = new List<HarnessOptimizationAttempt>();
        var scope = HarnessFiles.Hash(JsonSerializer.SerializeToUtf8Bytes(new { plan.EvaluatorId, plan.Objective, plan.Currency }));
        var runtime = new HarnessLearningRuntime(Path.Combine(store.MonitorDirectory(plan.BundleName), "learning", scope));
        var domains = plan.DevelopmentTasks.Select(t => plan.TaskDomains?[t.Id] ?? "unclassified").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // Never represent a mixture of domains as an independent family.
        var family = domains.Length == 1 ? domains[0] : "unclassified";
        var learning = new List<HarnessExperience>();
        var judgments = new List<object>();
        var id = store.NewRun(); var trials = new List<Trial>(); var rounds = new List<Round>();
        int executions = 0; long tokens = 0; decimal cost = 0;
        object? diagnostic = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); deadline.CancelAfter(plan.Timeout); var ct = deadline.Token;
        Task Journal(string stage, HarnessEvolutionResult? result = null) => store.Journal(id, new { schema = 1, parentRun=source?.RunId, id, stage, diagnostic, plan, active, executions, tokens, cost, trials, rounds, learning, judgments, result });
        async Task<HarnessEvolutionResult> Finish(HarnessEvolutionOutcome outcome, string reason)
        {
            var result = new HarnessEvolutionResult(id, outcome, baselineVersion, best == baselineVersion ? null : best, executions, rounds.Count, tokens, cost, reason);
            try { await Journal("finished", result); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { result = result with { Reason = reason + "; final journal unavailable: " + ex.GetType().Name }; }
            return result;
        }
        void AddUsage(HarnessResourceUsage usage)
        {
            if (usage is null || usage.Tokens < 0 || usage.Cost < 0 || usage.Currency != plan.Currency) throw new BudgetException("Invalid or incompatible usage currency.");
            if (plan.MaximumCampaignTokens is not null && usage.Tokens is null || plan.MaximumCampaignCost is not null && usage.Cost is null)
                throw new BudgetException("Usage missing; campaign budget cannot be verified.");
            tokens = checked(tokens + (usage.Tokens ?? 0)); cost += usage.Cost ?? 0;
            if (plan.MaximumCampaignTokens is { } t && tokens > t || plan.MaximumCampaignCost is { } c && cost > c) throw new BudgetException("Campaign token/cost budget exceeded.");
        }
        async Task<List<Trial>> Evaluate(IReadOnlyList<HarnessEvaluationTask> tasks, HarnessBundleVersion version, HarnessBundle bundle, int repeat, string stage)
        {
            var batch = new List<Trial>();
            var bundleChecks = HarnessBundleRules.Policy<HarnessCompletionPolicy>(bundle, HarnessAssetKind.CompletionCheck).RequiredChecks;
            foreach (var task in tasks)
            {
                ct.ThrowIfCancellationRequested();
                if (executions >= plan.MaximumTaskExecutions) throw new BudgetException("Task execution budget exhausted.");
                var trialId = Guid.NewGuid().ToString("N"); executions++; await Journal(stage + ":starting:" + trialId);
                var response = await evaluator.EvaluateAsync(new(id, trialId, task, version, bundle), ct).WaitAsync(ct);
                if (response is null) throw new InvalidDataException("Missing evaluation.");
                var excerpt = response.ExecutionEvidence;
                if (excerpt is { ValueKind: not System.Text.Json.JsonValueKind.Null } jsonEvidence
                    && (jsonEvidence.ValueKind is not (System.Text.Json.JsonValueKind.Object or System.Text.Json.JsonValueKind.Array) || jsonEvidence.GetRawText().Length > 16384))
                    throw new InvalidDataException("Execution evidence must be a bounded JSON object/array.");
                var result = response with { BehaviorProbes = response.BehaviorProbes is null ? null :
                    HarnessCorrectness.Freeze(response.BehaviorProbes), ExecutionEvidence = excerpt is { ValueKind: not System.Text.Json.JsonValueKind.Null } value ? value.Clone() : null, Checks = Array.AsReadOnly(response.Checks.ToArray()), Feedback = response.Feedback is null ? "" : response.Feedback[..Math.Min(response.Feedback.Length, 4096)] };
                if (string.IsNullOrWhiteSpace(result.EvidenceId) || result.EvidenceId.Length > 2048 || result.Checks.Any(c => c is null || string.IsNullOrWhiteSpace(c.Name) || string.IsNullOrWhiteSpace(c.EvidenceId))
                    || result.Checks.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count() != result.Checks.Count) throw new InvalidDataException("Invalid host evidence/checks.");
                var trial = new Trial(trialId, task.Id, repeat, version, result); trials.Add(trial); batch.Add(trial);
                await Journal(stage + ":completed:" + trialId);
                if (result.Metrics is { } metrics)
                {
                    if (metrics.Quality is < 0 or > 1 || metrics.ElapsedSeconds < 0) throw new InvalidDataException("Invalid quality/time metrics.");
                    AddUsage(metrics.Usage);
                }
                else if (plan.MaximumCampaignTokens is not null || plan.MaximumCampaignCost is not null) throw new BudgetException("Evaluation usage missing.");
                if (result.Completed && (result.Metrics is null || bundleChecks.Any(r => !result.Checks.Any(c => c.Name == r))
                    || result.Passed != result.Checks.All(c => c.Passed))) throw new InvalidDataException("Completed evaluation lacks mandatory checks or consistent outcome.");
            }
            return batch;
        }
        async Task<List<Trial>> Repeated(IReadOnlyList<HarnessEvaluationTask> tasks, HarnessBundleVersion version, HarnessBundle bundle, string stage)
        {
            var batch = new List<Trial>();
            for (int n = 1; n <= plan.Repeats; n++) batch.AddRange(await Evaluate(n % 2 == 1 ? tasks : Array.AsReadOnly(tasks.Reverse().ToArray()), version, bundle, n, stage));
            return batch;
        }
        async Task<HarnessEvolutionResult> ValidateBest()
        {
            if (!await store.ClaimValidation(plan.BundleName, plan.EvaluationSetId, id, plan.ValidationEvidenceIds, ct))
                return await Finish(HarnessEvolutionOutcome.EvaluationSetAlreadyUsed, "Validation set already claimed; no activation.");
            await Journal("validation-claimed");
            var oldValidation = new List<Trial>(); var newValidation = new List<Trial>();
            for (int n = 1; n <= plan.Repeats; n++)
            {
                if (n % 2 == 1)
                {
                    oldValidation.AddRange(await Evaluate(plan.ValidationTasks, baselineVersion, original, n, "original-validation"));
                    newValidation.AddRange(await Evaluate(plan.ValidationTasks, best, bestBundle, n, "candidate-validation"));
                }
                else
                {
                    newValidation.AddRange(await Evaluate(plan.ValidationTasks, best, bestBundle, n, "candidate-validation"));
                    oldValidation.AddRange(await Evaluate(plan.ValidationTasks, baselineVersion, original, n, "original-validation"));
                }
            }
            if (oldValidation.Concat(newValidation).Any(t => !t.Result.Completed)) return await Finish(HarnessEvolutionOutcome.IncompleteEvaluation, "Validation incomplete; claim retained.");
            if (!Gate(oldValidation, newValidation, plan.Gates, plan.Currency, 0)) return await Finish(HarnessEvolutionOutcome.ValidationRejected, "Validation quality/behavior/resource gate failed.");
            if (plan.TaskDomains is { } domains)
            {
                foreach (var group in newValidation.GroupBy(t => domains[t.TaskId]))
                {
                    var previous = oldValidation.Where(t => domains[t.TaskId] == group.Key).ToArray();
                    if (group.Any(t => !t.Result.Passed) || !Gate(previous, group.ToArray(), plan.Gates, plan.Currency, 0))
                        return await Finish(HarnessEvolutionOutcome.ValidationRejected, "Domain gate failed: " + group.Key);
                }
            }
            if (plan.Promotion == HarnessPromotionMode.CandidateOnly) return await Finish(HarnessEvolutionOutcome.ValidatedCandidate, "Validated candidate only; active bundle retained.");
            ct.ThrowIfCancellationRequested();
            try { await store.ActivateAsync(best, active.Revision, "Harness evolution " + id + ": unified gates passed", ct); }
            catch (InvalidOperationException) { return await Finish(HarnessEvolutionOutcome.ActivationConflict, "Active revision changed; no overwrite."); }
            return await Finish(HarnessEvolutionOutcome.Promoted, "Whole bundle passed development and one-use validation and was atomically activated.");
        }
        try
        {
            await Journal("started");
            if (await store.ValidationUsed(plan.BundleName, plan.EvaluationSetId, plan.ValidationEvidenceIds, ct))
                return await Finish(HarnessEvolutionOutcome.EvaluationSetAlreadyUsed, "Validation set already consumed; use a genuinely fresh dataset, not a renamed retry.");
            if (source!=null) return await ValidateBest();
            var baseline = await Repeated(plan.DevelopmentTasks, best, bestBundle, "original-development");
            if (baseline.Any(t => !t.Result.Completed)) return await Finish(HarnessEvolutionOutcome.IncompleteEvaluation, "Baseline incomplete; no optimization.");
            async Task RecordUnassigned(int round,HarnessResourceUsage bill)
            {
                var debit = new HarnessExperience(id + "-" + round,family,"Unassigned",HarnessEvidenceState.Unknown,0,0,bill.Tokens);
                learning.Add(debit);
                await runtime.RecordAsync(debit,ct);
            }
            var seen = new HashSet<string>(StringComparer.Ordinal) { best.ContentHash }; int rejected = 0, invalid = 0;
            for (int n = 1; n <= plan.MaximumRounds; n++)
            {
                var failed = (plan.Objective == HarnessOptimizationObjective.ResourceEfficiency ? baseline : baseline.Where(t => !t.Result.Passed || t.Result.Metrics!.Quality < 1)).ToArray();
                if (failed.Length == 0) break;
                var failures = failed.Select(t => new HarnessDevelopmentObservation(t.TaskId, plan.DevelopmentTasks.Single(x => x.Id == t.TaskId).Prompt,
                    t.Result.Feedback, t.Result.Checks, t.Result.EvidenceId, t.Result.Passed, t.Result.Metrics) { ExecutionEvidence = t.Result.ExecutionEvidence }).ToArray();
                HarnessDevelopmentObservation Observation(Trial t) => new(t.TaskId, plan.DevelopmentTasks.Single(x => x.Id == t.TaskId).Prompt,
                    t.Result.Feedback, t.Result.Checks, t.Result.EvidenceId, t.Result.Passed, t.Result.Metrics) { ExecutionEvidence = t.Result.ExecutionEvidence };
                var advice = await Advice(runtime,family,ct);
                var proposal = await optimizer.ProposeAsync(new(bestBundle, Array.AsReadOnly(failures), plan.Objective)
                {
                    Experience = advice.Length == 0 ? null : Array.AsReadOnly(advice),
                    ProtectedObservations = Array.AsReadOnly(baseline.Where(t => t.Result.Checks.Any(c => c.Passed)).Select(Observation).ToArray()),
                    PreviousAttempts = Array.AsReadOnly(attempts.ToArray()),
                }, ct).WaitAsync(ct);
                if (proposal is null) throw new InvalidDataException("Missing optimization proposal.");
                AddUsage(proposal.Usage);
                HarnessBundle candidateBundle; HarnessBundleVersion candidate;
                var candidateRule = "development-grounding";
                try
                {
                    if (proposal.RejectionRule is not null)
                    {
                        candidateRule = "optimizer-output";
                        if (System.Text.RegularExpressions.Regex.IsMatch(proposal.RejectionRule, "^[a-z0-9-]{1,64}$")) candidateRule += ":" + proposal.RejectionRule;
                        throw new InvalidDataException("Host rejected generator response");
                    }
                    if (string.IsNullOrWhiteSpace(proposal.Hypothesis) || proposal.Hypothesis.Length > 4096 || proposal.SourceTaskIds is null || proposal.SourceTaskIds.Count == 0
                        || proposal.SourceTaskIds.Any(t => !failed.Any(f => f.TaskId == t))) throw new InvalidDataException("Proposal not grounded in development failures.");
                    candidateRule = "bundle-schema";
                    candidateBundle = HarnessBundleRules.Freeze(proposal.Bundle);
                    candidateRule = "identity-and-required-checks";
                    if (candidateBundle.Name != original.Name || required.Except(HarnessBundleRules.Policy<HarnessCompletionPolicy>(candidateBundle, HarnessAssetKind.CompletionCheck).RequiredChecks, StringComparer.Ordinal).Any())
                        throw new InvalidDataException("Candidate changed identity or weakened mandatory completion checks.");
                    candidateRule = "tool-envelope";
                    var allowed = plan.AllowedToolIds ?? HarnessBundleRules.Policy<HarnessToolPolicy>(original, HarnessAssetKind.ToolPolicy).AllowedToolIds;
                    if (HarnessBundleRules.Policy<HarnessToolPolicy>(candidateBundle, HarnessAssetKind.ToolPolicy).AllowedToolIds.Except(allowed, StringComparer.Ordinal).Any())
                        throw new InvalidDataException("Candidate expanded tool access outside the host envelope.");
                    candidateRule = "bundle-import";
                    candidate = await store.ImportAsync(candidateBundle, ct);
                    candidateRule = "distinct-content";
                    if (!seen.Add(candidate.ContentHash)) throw new InvalidDataException("Repeated/unchanged bundle.");
                }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException or System.Text.Json.JsonException)
                {
                    // Stable host-owned rule IDs retain the failure location without logging model text.
                    var reason = "Invalid candidate [" + candidateRule + "]: " + ex.GetType().Name;
                    await RecordUnassigned(n,proposal.Usage);
                    rounds.Add(new(n, null, false, "", reason));
                    attempts.Add(new(n, null, false, reason, [])); await Journal("candidate-rejected");
                    if (++invalid >= 2) break; continue;
                }
                invalid = 0;
                var intervention = HarnessFiles.Hash(JsonSerializer.SerializeToUtf8Bytes(new
                {
                    from = best.ContentHash, to = candidate.ContentHash, tasks = plan.DevelopmentTasks,
                    plan.Repeats, failures = failures.Select(f => new { f.TaskId, checks = f.Checks.Select(c => new { c.Name,c.Passed }) })
                }));
                if (await runtime.IsRetiredAsync(intervention,ct))
                {
                    const string retired = "retired-development-regression";
                    await RecordUnassigned(n,proposal.Usage);
                    rounds.Add(new(n,candidate,false,proposal.Hypothesis,retired));
                    attempts.Add(new(n,candidateBundle,false,retired,[]));
                    await Journal(retired);
                    continue;
                }
                var candidateResults = await Repeated(plan.DevelopmentTasks, candidate, candidateBundle, "candidate-development:" + n);
                var evidence = Assess(baseline,candidateResults);
                foreach (var task in baseline.GroupBy(t => t.TaskId))
                {
                    var before = task.OrderBy(t => t.Repeat).ToArray();
                    var after = candidateResults.Where(t => t.TaskId == task.Key).OrderBy(t => t.Repeat).ToArray();
                    foreach (var probe in before[0].Result.BehaviorProbes ?? [])
                    {
                        HarnessBehaviorProbe[] Match(Trial[] batch) => batch.SelectMany(t =>
                            (t.Result.BehaviorProbes ?? []).Where(p => p.Input == probe.Input)).ToArray();
                        var left = Match(before); var right = Match(after);
                        var decision = left.Length == before.Length && right.Length == after.Length
                            ? HarnessCorrectness.Compare(left,right)
                            : new HarnessVerdict(HarnessEvidenceState.Unknown,HarnessOldExpectation.Unknown);
                        judgments.Add(new { round=n, task=task.Key, input=HarnessFiles.Hash(JsonSerializer.SerializeToUtf8Bytes(probe.Input)),
                            outcome=decision.State.ToString(), expectation=decision.OldExpectation.ToString() });
                    }
                }
                var kept = Gate(baseline, candidateResults, plan.Gates, plan.Currency, plan.Objective == HarnessOptimizationObjective.Quality ? plan.Gates.MinimumDevelopmentQualityGain : 0, plan.Objective == HarnessOptimizationObjective.ResourceEfficiency);
                var detail = GateDetail(baseline, candidateResults, plan.Gates, plan.Currency,
                    plan.Objective == HarnessOptimizationObjective.Quality ? plan.Gates.MinimumDevelopmentQualityGain : 0);
                if (!evidence.Allowed) detail = "independent-evidence:" + evidence.State;
                var changes = bestBundle.Assets.Except(candidateBundle.Assets).Concat(candidateBundle.Assets.Except(bestBundle.Assets));
                var strategy = string.Join("+",changes.Select(a => a.Kind.ToString()).Distinct().Order(StringComparer.Ordinal));
                static long? Meter(List<Trial> batch) => batch.Any(t => t.Result.Metrics?.Usage.Tokens is null)
                    ? null : batch.Sum(t => t.Result.Metrics!.Usage.Tokens!.Value);
                var state = !kept && evidence.State is (HarnessEvidenceState.Repaired or HarnessEvidenceState.Corroborated) ? HarnessEvidenceState.Unknown : evidence.State;
                var receipt = new HarnessExperience(id + "-" + n, family, strategy.Length == 0 ? "Reorder" : strategy,
                    state, Meter(baseline), Meter(candidateResults), proposal.Usage.Tokens, Intervention: intervention);
                learning.Add(receipt);
                await runtime.RecordAsync(receipt,ct);
                rounds.Add(new(n, candidate, kept, proposal.Hypothesis, kept ? "Quality gain with behavioral/cost/time/token gates passed" : detail));
                attempts.Add(new(n, candidateBundle, kept, detail, Array.AsReadOnly(candidateResults.Select(Observation).ToArray())));
                if (kept) { best = candidate; bestBundle = candidateBundle; baseline = candidateResults; rejected = 0; }
                // A repository round with no demonstrated gain has already spent the equivalent
                // of another baseline batch. Do not compound that loss on the same failures.
                else if (baseline.All(t => t.Result.RepositoryContract != null) &&
                    receipt.OriginalTokens is > 0 && receipt.CandidateTokens is { } used &&
                    receipt.LearningTokens is { } planning && (decimal)used + planning >= receipt.OriginalTokens.Value &&
                    !candidateResults.Any(t => t.Result.Passed && !baseline.Any(b => b.TaskId == t.TaskId && b.Result.Passed)))
                {
                    await Journal("repository-exploration-exhausted");
                    break;
                }
                else if (++rejected >= 2) break;
                await Journal("round-finished");
            }
            if (best == active.Version) return await Finish(HarnessEvolutionOutcome.NoImprovement, "No candidate met unified gates; active bundle retained.");
            return await ValidateBest();
        }
        catch (BudgetException ex) { return await Finish(HarnessEvolutionOutcome.BudgetExceeded, ex.Message); }
        catch (OperationCanceledException) { return await Finish(HarnessEvolutionOutcome.Cancelled, "Cancelled or timed out; no unfinished evaluation promoted."); }
        catch (Exception ex)
        {
            diagnostic = new { Type = ex.GetType().Name, ex.HResult, ex.StackTrace };
            return await Finish(HarnessEvolutionOutcome.Failed, "Run failed: " + ex.GetType().Name);
        }
    }

    private static string GateDetail(IReadOnlyList<Trial> original, IReadOnlyList<Trial> candidate, HarnessPromotionPolicy policy, string currency, decimal gain)
    {
        var reasons = new List<string>();
        if (candidate.Count != original.Count || candidate.Any(t => !t.Result.Completed || t.Result.Metrics is null)) return "incomplete-development";
        foreach (var old in original)
        {
            var next = candidate.Single(t => t.TaskId == old.TaskId && t.Repeat == old.Repeat);
            if (LostProbe(old.Result,next.Result)) reasons.Add("probe-regression:" + old.TaskId);
            foreach (var check in old.Result.Checks.Where(c => c.Passed && !next.Result.Checks.Any(n => n.Name == c.Name && n.Passed)))
                reasons.Add("check-regression:" + old.TaskId + ":" + check.Name);
            if (next.Result.Metrics!.Quality < old.Result.Metrics!.Quality) reasons.Add("quality-regression:" + old.TaskId);
        }
        var a = original.Select(t => t.Result.Metrics!).ToArray(); var b = candidate.Select(t => t.Result.Metrics!).ToArray();
        if (!OpenCodeGain(original,candidate,gain)) reasons.Add("insufficient-private-code-gain");
        if (b.Average(m => m.Quality) < a.Average(m => m.Quality) + gain) reasons.Add("insufficient-quality-gain");
        if (b.Sum(m => m.ElapsedSeconds) > a.Sum(m => m.ElapsedSeconds) * policy.MaximumDurationRatio) reasons.Add("duration-ratio-exceeded");
        if (a.Concat(b).Any(m => m.Usage.Currency != currency || m.Usage.Tokens is null || policy.RequireCostMetrics && m.Usage.Cost is null)) reasons.Add("missing-resource-metrics");
        else
        {
            if (b.Sum(m => m.Usage.Tokens!.Value) > a.Sum(m => m.Usage.Tokens!.Value) * policy.MaximumTokenRatio) reasons.Add("token-ratio-exceeded");
            if (policy.RequireCostMetrics && b.Sum(m => m.Usage.Cost!.Value) > a.Sum(m => m.Usage.Cost!.Value) * policy.MaximumCostRatio) reasons.Add("cost-ratio-exceeded");
        }
        return reasons.Count == 0 ? "quality-and-resource-gates-passed" : string.Join(";", reasons);
    }

    private static bool LostProbe(HarnessTaskEvaluation original, HarnessTaskEvaluation candidate)
    {
        if (original.ProbePasses is not { } before) return false;
        var after = candidate.ProbePasses;
        return after == null || before.Length != after.Length ||
            before.Where((bit,i) => bit == '1' && after[i] != '1').Any();
    }

    // A better receipt alone cannot promote an open programming campaign.
    private static bool OpenCodeGain(IReadOnlyList<Trial> original, IReadOnlyList<Trial> candidate, decimal gain)
    {
        static bool Open(Trial t) => t.Result.ExecutionEvidence is { ValueKind: JsonValueKind.Object } e &&
            e.TryGetProperty("openVerifier", out var marker) && marker.ValueKind == JsonValueKind.True;
        static bool Correct(Trial t) => t.Result.Checks.Any(c => c.Name == "behavior" && c.Passed);
        if (!original.Any(Open) && !candidate.Any(Open)) return true;
        return original.All(Open) && candidate.All(Open) &&
            candidate.Count(Correct) >= original.Count(Correct) + gain * original.Count;
    }

    private static async Task<HarnessAdvice[]> Advice(HarnessLearningRuntime runtime,string family,CancellationToken ct)
    {
        var advice = await runtime.AdviseAsync(family,ct);
        if (family != "unclassified") return advice.Take(8).ToArray();
        // The service's default plan has no domain labels. Keep evidence local to the same
        // bundle and evaluator. Different interventions are not independent domains.
        var rows = await runtime.ReadAsync(ct);
        var local = advice.Where(a => a.Retired).ToList();
        var costs = rows.Where(r => r.Strategy == "Unassigned").ToArray();
        if (costs.Any(r => r.LearningTokens == null)) return local.Take(8).ToArray();
        var debt = costs.Sum(r => (decimal)r.LearningTokens!.Value);
        foreach (var group in rows.Where(r => r.Family == family).GroupBy(r => r.Strategy))
        {
            if (local.Any(a => a.Strategy == group.Key) || group.Any(r => r.Intervention == null ||
                r.OriginalTokens == null || r.CandidateTokens == null || r.LearningTokens == null ||
                r.State is not (HarnessEvidenceState.Corroborated or HarnessEvidenceState.Repaired))) continue;
            var gains = group.GroupBy(r => r.Intervention).Select(g => g.Min(r =>
                (decimal)r.OriginalTokens!.Value - r.CandidateTokens!.Value - r.LearningTokens!.Value)).ToArray();
            if (gains.Length >= 2 && gains.Min() > 0 && gains.Sum() - gains.Max() > debt)
                local.Add(new(group.Key,1,gains.Sum()-debt,false));
        }
        return local.Take(8).ToArray();
    }

    private static (bool Allowed, HarnessEvidenceState State) Assess(IReadOnlyList<Trial> original, IReadOnlyList<Trial> candidate)
    {
        if (candidate.Count != original.Count || candidate.Any(t => !t.Result.Completed))
            return (false,HarnessEvidenceState.Unknown);
        var repaired = false;
        var corroborated = false;
        foreach (var tasks in original.GroupBy(t => t.TaskId))
        {
            var a = tasks.OrderBy(t => t.Repeat).Select(t => t.Result).ToArray();
            var b = candidate.Where(t => t.TaskId == tasks.Key).OrderBy(t => t.Repeat).Select(t => t.Result).ToArray();
            if (a.Length != b.Length) return (false,HarnessEvidenceState.Unknown);
            if (a.Concat(b).Any(t => t.RepositoryContract != a[0].RepositoryContract))
                return (false,HarnessEvidenceState.Unknown);
            if (b.Any(t => t.RepositoryContract != null && t.Feedback == "regression"))
                return (false,HarnessEvidenceState.Regressed);
            foreach (var (old,next) in a.Zip(b))
                if (LostProbe(old,next) || old.Passed && !next.Passed ||
                    old.Checks.Any(c => c.Passed && !next.Checks.Any(n => n.Name == c.Name && n.Passed)))
                    return (false,HarnessEvidenceState.Regressed);
            // Existing project sessions already execute frozen private tests and disjoint
            // generated cases. Never count a single channel or two repeats as corroboration.
            if ((a.Length >= 2 || a.Concat(b).All(t => t.ProbesReplayed)) && a[0].PrivateCases is > 0 && a[0].ProbePasses is { } initial &&
                b[0].ProbePasses is { } final && final.Length == initial.Length &&
                a.All(t => t.PrivateCases == a[0].PrivateCases && t.ProbePasses == initial) &&
                b.All(t => t.PrivateCases == a[0].PrivateCases && t.ProbePasses == final && t.Passed))
            {
                int split = a[0].PrivateCases!.Value;
                bool Fixed(int i) => initial[i] == '0' && final[i] == '1';
                corroborated |= split < initial.Length && Enumerable.Range(0,split).Any(Fixed) &&
                    Enumerable.Range(split,initial.Length-split).Any(Fixed);
            }
            if (a.Concat(b).All(t => t.BehaviorProbes == null)) continue;
            var keys = a[0].BehaviorProbes?.Select(p => p.Input).ToHashSet();
            if (keys is not { Count: > 0 } || a.Concat(b).Any(t => t.BehaviorProbes == null ||
                !keys.SetEquals(t.BehaviorProbes.Select(p => p.Input)))) return (false,HarnessEvidenceState.Unknown);
            foreach (var key in keys)
            {
                HarnessBehaviorProbe[] For(HarnessTaskEvaluation[] batch) =>
                    batch.Select(t => t.BehaviorProbes!.Single(p => p.Input == key)).ToArray();
                var verdict = HarnessCorrectness.Compare(For(a),For(b));
                if (verdict.State is not (HarnessEvidenceState.Preserved or HarnessEvidenceState.Repaired))
                    return (false,verdict.State);
                repaired |= verdict.State == HarnessEvidenceState.Repaired;
            }
        }
        return (true,repaired ? HarnessEvidenceState.Repaired :
            corroborated ? HarnessEvidenceState.Corroborated : HarnessEvidenceState.Preserved);
    }

    private static bool Gate(IReadOnlyList<Trial> original, IReadOnlyList<Trial> candidate, HarnessPromotionPolicy policy, string currency, decimal gain, bool requireResourceGain = false)
    {
        if (!Assess(original,candidate).Allowed || candidate.Any(t => t.Result.Metrics is null)) return false;
        foreach (var old in original)
        {
            var next = candidate.Single(t => t.TaskId == old.TaskId && t.Repeat == old.Repeat);
            if (LostProbe(old.Result,next.Result) || old.Result.Checks.Any(c => c.Passed && !next.Result.Checks.Any(n => n.Name == c.Name && n.Passed))
                || old.Result.Passed && !next.Result.Passed || next.Result.Metrics!.Quality < old.Result.Metrics!.Quality) return false;
        }
        var a = original.Select(t => t.Result.Metrics!).ToArray(); var b = candidate.Select(t => t.Result.Metrics!).ToArray();
        if (a.Concat(b).Any(m => m.Usage.Currency != currency || m.Usage.Tokens is null || policy.RequireCostMetrics && m.Usage.Cost is null)) return false;
        var resourceGain = !requireResourceGain
            || a.Sum(m => m.Usage.Tokens!.Value) > 0 && b.Sum(m => m.Usage.Tokens!.Value) <= a.Sum(m => m.Usage.Tokens!.Value) * (1 - policy.MinimumResourceReduction)
            || policy.RequireCostMetrics && a.Sum(m => m.Usage.Cost!.Value) > 0 && b.Sum(m => m.Usage.Cost!.Value) <= a.Sum(m => m.Usage.Cost!.Value) * (1 - policy.MinimumResourceReduction)
            || a.Sum(m => m.ElapsedSeconds) > 0 && b.Sum(m => m.ElapsedSeconds) <= a.Sum(m => m.ElapsedSeconds) * (1 - policy.MinimumResourceReduction);
        return resourceGain && OpenCodeGain(original,candidate,gain) && b.Average(m => m.Quality) >= a.Average(m => m.Quality) + gain
            && b.Sum(m => m.ElapsedSeconds) <= a.Sum(m => m.ElapsedSeconds) * policy.MaximumDurationRatio
            && b.Sum(m => m.Usage.Tokens!.Value) <= a.Sum(m => m.Usage.Tokens!.Value) * policy.MaximumTokenRatio
            && (!policy.RequireCostMetrics || b.Sum(m => m.Usage.Cost!.Value) <= a.Sum(m => m.Usage.Cost!.Value) * policy.MaximumCostRatio);
    }
    private static HarnessEvolutionPlan Freeze(HarnessEvolutionPlan plan, bool transfer)
    {
        ArgumentNullException.ThrowIfNull(plan); HarnessBundleRules.CheckName(plan.BundleName);
        ArgumentException.ThrowIfNullOrWhiteSpace(plan.EvaluationSetId); ArgumentException.ThrowIfNullOrWhiteSpace(plan.EvaluatorId);
        ArgumentNullException.ThrowIfNull(plan.Gates); ArgumentNullException.ThrowIfNull(plan.DevelopmentTasks); ArgumentNullException.ThrowIfNull(plan.ValidationTasks);
        if (plan.EvaluationSetId.Length > 256 || plan.EvaluatorId.Length > 256 || plan.MaximumRounds is < 1 or > 3 || plan.Repeats is < 1 or > 3
            || plan.MaximumTaskExecutions is < 1 or > 512 || plan.MaximumCampaignTokens < 0 || plan.MaximumCampaignCost < 0 || string.IsNullOrWhiteSpace(plan.Currency) || plan.Currency.Length > 16
            || plan.Timeout <= TimeSpan.Zero || plan.Timeout > TimeSpan.FromHours(1) || !Enum.IsDefined(plan.Promotion) || !Enum.IsDefined(plan.Objective)
            || plan.AllowedToolIds is not null && (plan.AllowedToolIds.Count > 128 || plan.AllowedToolIds.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 256))
            || plan.Gates.MinimumResourceReduction is <= 0 or > 1 || plan.Gates.MinimumDevelopmentQualityGain is <= 0 or > 1 || plan.Gates.MaximumCostRatio < 0 || plan.Gates.MaximumDurationRatio < 0 || plan.Gates.MaximumTokenRatio < 0)
            throw new ArgumentException("Invalid harness plan/budgets.");
        static string NormalizePrompt(string prompt) => prompt.ReplaceLineEndings("\n").Trim();
        var dev = plan.DevelopmentTasks.ToArray(); var val = plan.ValidationTasks.ToArray();
        if (dev.Length is < 2 or > 16 || val.Length is < 2 or > 16 || dev.Concat(val).Any(t => t is null || string.IsNullOrWhiteSpace(t.Id) || t.Id.Length > 256 || string.IsNullOrWhiteSpace(t.Prompt) || t.Prompt.Length > 16384)
            || dev.Concat(val).Select(t => t.Id).Distinct(StringComparer.Ordinal).Count() != dev.Length + val.Length
            || dev.Select(t => NormalizePrompt(t.Prompt)).Distinct(StringComparer.Ordinal).Count() != dev.Length
            || val.Select(t => NormalizePrompt(t.Prompt)).Distinct(StringComparer.Ordinal).Count() != val.Length
            || dev.Select(t => NormalizePrompt(t.Prompt)).Intersect(val.Select(t => NormalizePrompt(t.Prompt)), StringComparer.Ordinal).Any()
            || plan.Repeats * ((transfer ? 0 : 1 + plan.MaximumRounds) * dev.Length + 2 * val.Length) > plan.MaximumTaskExecutions) throw new ArgumentException("Invalid disjoint task splits or task execution budget.");
        var evidence = plan.ValidationEvidenceIds?.ToArray();
        if (evidence is not null && (evidence.Length != val.Length || evidence.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 256)
            || evidence.Distinct(StringComparer.Ordinal).Count() != evidence.Length)) throw new ArgumentException("Invalid validation evidence identities.");
        if (plan.TaskDomains is { } map)
        {
            var domains = new Dictionary<string,string>(map, StringComparer.Ordinal);
            if (evidence == null || domains.Count != dev.Length + val.Length ||
                dev.Concat(val).Any(t => !domains.ContainsKey(t.Id)))
                throw new ArgumentException("Domain evaluation requires full task coverage and one-use evidence IDs.");
            foreach (var name in domains.Values) HarnessBundleRules.CheckName(name);
            var unseen = val.Select(t => domains[t.Id]).Distinct().ToArray();
            if (unseen.Length < 2 || unseen.Intersect(dev.Select(t => domains[t.Id])).Any())
                throw new ArgumentException("Require two or more unseen validation domains.");
            plan = plan with { TaskDomains = new System.Collections.ObjectModel.ReadOnlyDictionary<string,string>(domains) };
        }
        return plan with { ValidationEvidenceIds = evidence is null ? null : Array.AsReadOnly(evidence), DevelopmentTasks = Array.AsReadOnly(dev), ValidationTasks = Array.AsReadOnly(val), AllowedToolIds = plan.AllowedToolIds is null ? null : Array.AsReadOnly(plan.AllowedToolIds.ToArray()) };
    }
}
