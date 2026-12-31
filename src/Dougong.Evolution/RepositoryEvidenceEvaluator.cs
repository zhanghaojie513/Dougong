using System.Diagnostics;
using System.Text.Json;

namespace Dougong.Evolution;

/// <summary>Raw test runner events. Failure is a stable exception/site fingerprint, empty on pass.
/// Changed refers to the test definition in the input revision, never a future commit.</summary>
public sealed record RepositoryEvent(string Id, string Outcome, string Failure, bool Covered, bool Changed)
{
    /// <summary>Frozen identity of a relation derived from passing calls. Null on original tests.
    /// Each distinct input must have its own event ID. Never count siblings as independent votes.</summary>
    public string? Relation { get; init; }
}
public sealed record RepositoryTestReplay(string Snapshot, string TestTree, string Target, string Change, RepositoryEvent[] Events);
public sealed record RepositoryAttempt(string? Change, HarnessResourceUsage Usage);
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
        return run with { Events = run.Events.OrderBy(e => e.Id,StringComparer.Ordinal).ToArray() };
    }

    private static bool Same(RepositoryTestReplay x, RepositoryTestReplay y) =>
        x with { Events = y.Events } == y && x.Events.SequenceEqual(y.Events);

    public async Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest request, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        async Task<RepositoryTestReplay> Run(string? change) =>
            Freeze(await sandbox.ReplayAsync(request.Task,change,ct),change);
        var before = await Run(null);
        var controls = before.Events.Where(e => e.Relation != null && e.Covered && e.Outcome == "passed")
            .GroupBy(e => e.Relation).Where(g => g.Count() >= 2).Select(g => g.Key).ToHashSet();
        var targets = before.Events.Where(e => (e.Changed || e.Relation != null) && e.Covered && e.Outcome == "failed").ToArray();
        var guards = before.Events.Count(e => e.Outcome == "passed" && e.Covered && !e.Changed && e.Relation == null);
        var contract = HarnessFiles.Hash(JsonSerializer.SerializeToUtf8Bytes(before));
        HarnessTaskEvaluation Result(string reason, bool complete, HarnessResourceUsage usage)
        {
            bool passed = reason == "reproduced-repair";
            return new(complete,passed,[new("behavior",passed,request.TrialId)],
                new(passed ? 1 : 0,(decimal)clock.Elapsed.TotalSeconds,usage),reason,request.TrialId)
                { RepositoryContract = contract, ExecutionEvidence = JsonSerializer.SerializeToElement(
                    new { failures = targets.Length, derived = targets.Count(e => e.Relation != null), guards, reason }) };
        }
        if (targets.Length == 0 || guards == 0 ||
            targets.Any(e => e.Relation != null && !controls.Contains(e.Relation)) ||
            !Same(before,await Run(null)))
            return Result("insufficient-reproduction",false,new(0,0,currency));
        var attempt = await sandbox.GenerateAsync(request,ct);
        if (string.IsNullOrWhiteSpace(attempt.Change)) return Result("invalid-edit",true,attempt.Usage);
        var after = await Run(attempt.Change);
        if (!Same(after,await Run(attempt.Change)) || !Same(before,await Run(null)) ||
            before.Snapshot != after.Snapshot || before.TestTree != after.TestTree || before.Target != after.Target ||
            !before.Events.Select(e => (e.Id,e.Changed,e.Relation)).SequenceEqual(after.Events.Select(e => (e.Id,e.Changed,e.Relation))))
            return Result("unstable-or-changed-contract",false,attempt.Usage);
        var fixedAll = true;
        var drift = false;
        foreach (var (a,b) in before.Events.Zip(after.Events))
        {
            if (a.Outcome == "failed" && a.Covered && (a.Changed || a.Relation != null))
                fixedAll &= b.Outcome == "passed" && b.Covered;
            if (a.Outcome == "passed" && (b.Outcome != "passed" || a.Covered && !b.Covered))
                return Result("regression",true,attempt.Usage);
            if (a.Outcome == "skipped" && a != b || a.Outcome == "failed" && b != a && b.Outcome != "passed")
                drift = true;
        }
        if (drift) return Result("unexplained-drift",true,attempt.Usage);
        return Result(fixedAll ? "reproduced-repair" : "unresolved",true,attempt.Usage);
    }
}
