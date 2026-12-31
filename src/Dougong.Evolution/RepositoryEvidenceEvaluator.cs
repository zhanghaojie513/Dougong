using System.Diagnostics;
using System.Text.Json;

namespace Dougong.Evolution;

/// <summary>Raw test runner events. Failure is a stable exception/site fingerprint, empty on pass.
/// Changed refers to the test definition in the input revision, never a future commit.</summary>
public sealed record RepositoryEvent(string Id, string Outcome, string Failure, bool Covered, bool Changed)
{
    /// <summary>Original test was an expected failure, explicitly re-enabled before generation.
    /// Keep the marker unchanged while replaying the candidate.</summary>
    public bool Reactivated { get; init; }
    /// <summary>Frozen identity of a relation derived from passing calls. Null on original tests.
    /// Each distinct input must have its own event ID. Never count siblings as independent votes.</summary>
    public string? Relation { get; init; }
}
public sealed record RepositoryTestReplay(string Snapshot, string TestTree, string Target, string Change, RepositoryEvent[] Events)
{
    /// <summary>Actual declaration IDs changed in the isolated snapshot, as measured by the host.</summary>
    public string[] EditedMethods { get; init; } = [];
    public RepositoryInvocation[] Calls { get; init; } = [];
    /// <summary>Host-extracted pre-edit expectations. Must remain frozen across every replay.</summary>
    public RepositoryAssertion[] Assertions { get; init; } = [];
    /// <summary>Observed repository equalities with independently traced operands.</summary>
    public RepositoryRelationObservation[] Relations { get; init; } = [];
}
public sealed record RepositoryAttempt(string? Change, HarnessResourceUsage Usage)
{
    /// <summary>All members in the atomic edit. Required for a graph-aware sandbox.</summary>
    public string[] EditedMethods { get; init; } = [];
}
public sealed record RepositoryGenerationEvidence(string[] FailingTests, RepositoryInvocation[] TargetCalls,
    string[] ReferenceFiles);

public interface IRepositorySandbox
{
    // Null selects the pristine tree. Each execution must start from a fresh isolated copy.
    Task<RepositoryTestReplay> ReplayAsync(HarnessEvaluationTask task, string? change, CancellationToken ct);
    Task<RepositoryAttempt> GenerateAsync(HarnessEvaluationRequest request, CancellationToken ct);
}

/// <summary>Discovers reproducible repository regressions without a host answer key.
/// A repaired test is conditional evidence, not independent semantic corroboration.</summary>
public sealed class RepositoryEvidenceEvaluator(IRepositorySandbox sandbox, string currency = "USD") : IHarnessBundleEvaluator
{
    private static RepositoryTestReplay Freeze(RepositoryTestReplay run, string? change)
    {
        if (run.Change != (change ?? "") || string.IsNullOrWhiteSpace(run.Snapshot) ||
            string.IsNullOrWhiteSpace(run.TestTree) || string.IsNullOrWhiteSpace(run.Target) ||
            run.Events is not { Length: > 0 and <= 100000 } ||
            run.Events.Any(e => e == null || string.IsNullOrWhiteSpace(e.Id) ||
                e.Relation != null && (e.Changed || string.IsNullOrWhiteSpace(e.Relation)) ||
                e.Outcome is not ("passed" or "failed" or "skipped") ||
                (e.Outcome == "failed" ? string.IsNullOrWhiteSpace(e.Failure) : e.Failure != "")) ||
            run.Events.DistinctBy(e => e.Id).Count() != run.Events.Length)
            throw new InvalidDataException("Invalid repository replay.");
        var assertions = RepositoryConstraints.Freeze(run.Assertions);
        var tests = run.Events.Where(e => e.Covered && e.Relation == null && e.Outcome != "skipped")
            .Select(e => e.Id).ToHashSet();
        if (change == null && assertions.Any(a => !tests.Contains(a.Test)))
            throw new InvalidDataException("Assertion lacks original coverage.");
        var edits = RepositoryCallEvidence.Edits(run.EditedMethods);
        if (change == null && edits.Length != 0) throw new InvalidDataException("Dirty baseline.");
        var calls = RepositoryCallEvidence.Freeze(run.Calls, run.Events);
        return run with { EditedMethods = edits, Calls = calls, Events = run.Events.OrderBy(e => e.Id, StringComparer.Ordinal).ToArray(),
            Assertions = assertions, Relations = RepositoryObservedRelations.Freeze(run with { Calls = calls }) };
    }

    private static bool Same(RepositoryTestReplay x, RepositoryTestReplay y) =>
        x with { EditedMethods = y.EditedMethods, Calls = y.Calls, Events = y.Events, Assertions = y.Assertions,
            Relations = y.Relations } == y && x.Events.SequenceEqual(y.Events)
        && x.EditedMethods.SequenceEqual(y.EditedMethods) && x.Calls.SequenceEqual(y.Calls) &&
        RepositoryConstraints.Same(x.Assertions, y.Assertions) && RepositoryObservedRelations.Same(x.Relations, y.Relations);

    public async Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest request, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        async Task<RepositoryTestReplay> Run(string? change) =>
            Freeze(await sandbox.ReplayAsync(request.Task, change, ct), change);
        var before = await Run(null);
        var controls = before.Events.Where(e => e.Relation != null && e.Covered && e.Outcome == "passed")
            .GroupBy(e => e.Relation).Where(g => g.Count() >= 2).Select(g => g.Key).ToHashSet();
        var repeat = before.Assertions.Length == 0 && before.Calls.Length == 0 ? null : await Run(null);
        var interventions = new Dictionary<string, RepositoryTestReplay?>();
        bool intervened = false;
        async Task<RepositoryTestReplay?> Suppress(string method)
        {
            if (sandbox is not IRepositoryInterventionSandbox probes) return null;
            if (interventions.TryGetValue(method, out var cached)) return cached;
            if (interventions.Count >= 5) return null;
            var first = await probes.SuppressAsync(request.Task, method, ct);
            if (first == null) return interventions[method] = null;
            intervened = true;
            var a = Freeze(first, "suppress:" + method);
            var second = await probes.SuppressAsync(request.Task, method, ct);
            if (!a.EditedMethods.SequenceEqual([method]) || second == null || !Same(a, Freeze(second, a.Change)) ||
                a.Snapshot != before.Snapshot || a.TestTree != before.TestTree || a.Target != before.Target ||
                !a.Events.Select(e => (e.Id, e.Changed, e.Relation, e.Reactivated))
                    .SequenceEqual(before.Events.Select(e => (e.Id, e.Changed, e.Relation, e.Reactivated))) ||
                !RepositoryConstraints.Same(a.Assertions, before.Assertions))
                throw new InvalidDataException("Intervention changed the test contract.");
            return interventions[method] = a;
        }
        bool stable = repeat != null && Same(before, repeat);
        var relations = stable && before.Relations.Length != 0
            ? await RepositoryObservedRelations.DiscoverAsync(before, Suppress) : new RepositoryObservedRelations();
        var flow = stable
            ? await RepositoryCallEvidence.DiscoverAsync(before, Suppress)
            : new RepositoryCallEvidence.Discovery([], []);
        var recoveredSites = flow.Targets.Select(c => c.Test).ToHashSet();
        var judgments = RepositoryConstraints.Assess(before.Target, before.Assertions, repeat?.Assertions ?? []);
        var supported = judgments.GroupBy(j => j.Test)
            .Where(g => g.All(j => j.Expectation == HarnessOldExpectation.Supported))
            .Select(g => g.Key).ToHashSet();
        var disputed = judgments.Where(j => j.Expectation == HarnessOldExpectation.Disputed)
            .Select(j => j.Test).ToHashSet();
        var sites = before.Assertions.Where(a => a.Failure != null && supported.Contains(a.Test))
            .Select(a => (a.Test, a.Failure)).ToHashSet();
        var corroborated = RepositoryRepairScope.Corroborated(before);
        var targets = before.Events.Where(e => (corroborated.Contains(e.Id) || e.Changed || e.Relation != null || recoveredSites.Contains(e.Id) || sites.Contains((e.Id, e.Failure)))
            && e.Covered && e.Outcome == "failed").ToArray();
        var targetIds = targets.Select(e => e.Id).ToHashSet();
        var guards = before.Events.Count(e => e.Outcome == "passed" && e.Covered && !e.Changed && e.Relation == null);
        var contract = HarnessFiles.Hash(JsonSerializer.SerializeToUtf8Bytes(new
        { before, guards = flow.Guards.ToArray(), targets = flow.Targets.ToArray(),
            relationTargets = relations.Targets.Order(StringComparer.Ordinal).ToArray() }));
        HarnessTaskEvaluation Result(string reason, bool complete, HarnessResourceUsage usage)
        {
            bool passed = reason == "reproduced-repair";
            return new(complete, passed, [new("behavior", passed, request.TrialId)],
                new(passed ? 1 : 0, (decimal)clock.Elapsed.TotalSeconds, usage), reason, request.TrialId)
            {
                RepositoryContract = contract,
                ExecutionEvidence = JsonSerializer.SerializeToElement(
                    new { failures = targets.Length, distinctSourceFailures = corroborated.Count, derived = targets.Count(e => e.Relation != null), witnessed = relations.Targets.Count, guards, sensitive = flow.Guards.Select(c => c.Test).Distinct().Count(), crossFile = flow.Guards.Count(c => c.Caller != null), reactivated = recoveredSites.Count, supported = supported.Count, disputed = disputed.Count, reason })
            };
        }
        if (repeat != null && !Same(before, repeat))
            return Result("insufficient-reproduction", false, new(0, 0, currency));
        if (intervened && !Same(before, await Run(null)))
            return Result("intervention-drift", false, new(0, 0, currency));
        if (disputed.Count != 0)
            return Result("conflicting-expectations", false, new(0, 0, currency));
        if (targets.Length == 0 || guards == 0 ||
            recoveredSites.Count != 0 && before.Events.Any(e => e.Reactivated && e.Outcome == "failed" &&
                !recoveredSites.Contains(e.Id) && !relations.Targets.Contains(e.Id)) ||
            targets.Any(e => e.Reactivated && !recoveredSites.Contains(e.Id) && !relations.Targets.Contains(e.Id)) ||
            targets.Any(e => e.Relation != null && !controls.Contains(e.Relation)) ||
            repeat == null && !Same(before, await Run(null)))
            return Result("insufficient-reproduction", false, new(0, 0, currency));
        var targetCalls = before.Calls.Where(c => targetIds.Contains(c.Test)).ToArray();
        var trusted = corroborated.Concat(relations.Targets).ToHashSet();
        if ((before.Calls.Length > 0 || sandbox is IRepositoryInterventionSandbox) &&
            (!targetIds.IsSubsetOf(trusted) || RepositoryRepairScope.HasUnresolvedFailure(before, targetIds, targetCalls)))
            return Result("insufficient-independent-coverage", false, new(0, 0, currency));
        var attempt = await sandbox.GenerateAsync(request with
        {
            RepositoryEvidence = new(targets.Select(e => e.Id).ToArray(), [.. targetCalls],
                relations.ReferenceFiles.Order(StringComparer.Ordinal).ToArray())
        }, ct);
        if (string.IsNullOrWhiteSpace(attempt.Change)) return Result("invalid-edit", true, attempt.Usage);
        var edits = RepositoryCallEvidence.Edits(attempt.EditedMethods);
        if (edits.Select(RepositoryObservedRelations.FileOf).Any(relations.ReferenceFiles.Contains))
            return Result("modified-reference", true, attempt.Usage);
        if (before.Calls.Length != 0 && !RepositoryCallEvidence.Reached(targetCalls, edits) ||
            before.Relations.Any(r => relations.Targets.Contains(r.Test) && !r.SubjectPath.Any(edits.Contains)) ||
            flow.Targets.GroupBy(c => c.Test).Any(group => !group.Any(c =>
                edits.Contains(c.Method) || c.Caller != null && edits.Contains(c.Caller))))
            return Result("unobserved-edit", true, attempt.Usage);
        var after = await Run(attempt.Change);
        if (!Same(after, await Run(attempt.Change)) || !Same(before, await Run(null)) ||
            !edits.SequenceEqual(after.EditedMethods) ||
            !RepositoryConstraints.Same(before.Assertions, after.Assertions) ||
            !RepositoryObservedRelations.Same(before.Relations, after.Relations, compareActual: false) ||
            before.Snapshot != after.Snapshot || before.TestTree != after.TestTree || before.Target != after.Target ||
            !before.Events.Select(e => (e.Id, e.Changed, e.Relation, e.Reactivated)).SequenceEqual(after.Events.Select(e => (e.Id, e.Changed, e.Relation, e.Reactivated))))
            return Result("unstable-or-changed-contract", false, attempt.Usage);
        if (before.Calls.Length != 0 && !RepositoryCallEvidence.Reached(
                after.Calls.Where(c => targetIds.Contains(c.Test)).ToArray(), edits))
            return Result("regression", true, attempt.Usage);
        var afterCalls = after.Calls.ToHashSet();
        if (!flow.Guards.IsSubsetOf(afterCalls)) return Result("regression", true, attempt.Usage);
        var fixedAll = flow.Targets.IsSubsetOf(afterCalls);
        var reachedSites = after.Calls.Select(c => (c.Test, c.Method)).ToHashSet();
        fixedAll &= before.Assertions.Where(a => a.Method != null && a.Failure != null && targetIds.Contains(a.Test))
            .All(a => reachedSites.Contains((a.Test, a.Method!)));
        var drift = false;
        foreach (var (a, b) in before.Events.Zip(after.Events))
        {
            if (targetIds.Contains(a.Id))
                fixedAll &= b.Outcome == "passed" && b.Covered;
            if (a.Outcome == "passed" && (b.Outcome != "passed" || a.Covered && !b.Covered))
                return Result("regression", true, attempt.Usage);
            if (a.Outcome == "skipped" && a != b || a.Outcome == "failed" && b != a && b.Outcome != "passed")
                drift = true;
            if (before.Calls.Length != 0 && a.Outcome == "failed" && !targetIds.Contains(a.Id) && a != b)
                drift = true;
        }
        if (drift) return Result("unexplained-drift", true, attempt.Usage);
        if (!fixedAll) return Result("unresolved", true, attempt.Usage);
        var files = edits.Select(m => m.Split(':')[0]).Distinct().ToArray();
        if (files.Length > 1)
        {
            if (files.Length > 16 || sandbox is not IRepositoryFileReplay ablation)
                return Result("unverified-coordination", false, attempt.Usage);
            var losses = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var path in files)
            {
                var remaining = edits.Where(m => m.Split(':')[0] != path).ToArray();
                var omitted = edits.Except(remaining).ToHashSet();
                var key = "omit:" + path + ":" + attempt.Change;
                async Task<RepositoryTestReplay?> Omit()
                {
                    var replay = await ablation.WithoutFileAsync(request.Task, attempt.Change, path, ct);
                    return replay == null ? null : Freeze(replay, key);
                }
                var first = await Omit();
                if (first == null || await Omit() is not { } second || !Same(first, second))
                    return Result("unverified-coordination", false, attempt.Usage);
                var lost = RepositoryRepairScope.LostTargets(before, first, remaining, targetIds, omitted);
                if (lost.Count == 0) return Result("unverified-coordination", false, attempt.Usage);
                losses.Add(path, lost);
            }
            if (!Same(before, await Run(null))) return Result("intervention-drift", false, attempt.Usage);
            if (!RepositoryRepairScope.Coordinated(before, after, losses))
                return Result("unverified-coordination", false, attempt.Usage);
        }
        return Result("reproduced-repair", true, attempt.Usage);
    }
}
