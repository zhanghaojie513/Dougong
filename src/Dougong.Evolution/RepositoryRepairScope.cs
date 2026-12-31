namespace Dougong.Evolution;

/// <summary>Replay a candidate with exactly one file restored to its pristine contents.
/// The replay Change must be "omit:" + path + ":" + change. Null means unavailable.</summary>
public interface IRepositoryFileReplay : IRepositorySandbox
{
    Task<RepositoryTestReplay?> WithoutFileAsync(HarnessEvaluationTask task, string change, string path, CancellationToken ct);
}

internal static class RepositoryRepairScope
{
    // One passing guard only proves sensitivity. Each failing observation needs a
    // different input from a disjoint source on the same exercised production path.
    internal static HashSet<string> Corroborated(RepositoryTestReplay before)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var failures = before.Events.Where(e => e.Covered && e.Outcome == "failed" && e.Relation == null)
            .ToDictionary(e => e.Id);
        var calls = before.Calls.Select(c => (c.Test, c.Method)).ToHashSet();
        var candidates = before.Assertions.Where(a =>
            failures.TryGetValue(a.Test, out var failure) && a.Failure == failure.Failure &&
            a.Method != null && calls.Contains((a.Test, a.Method)) &&
            !a.Origins.Contains(before.Target, StringComparer.OrdinalIgnoreCase) &&
            !a.Origins.Contains(a.Method, StringComparer.OrdinalIgnoreCase));
        foreach (var group in candidates.GroupBy(a => a.Method))
        {
            var rows = group.ToArray();
            if (rows.Length is < 2 or > 128) continue;
            foreach (var a in rows)
            {
                if (rows.Any(b => a.Test != b.Test && a.Input != b.Input &&
                    !a.Origins.Intersect(b.Origins, StringComparer.OrdinalIgnoreCase).Any()))
                    result.Add(a.Test);
            }
        }
        return result;
    }

    internal static bool Necessary(RepositoryTestReplay before, RepositoryTestReplay partial,
        string[] remaining, HashSet<string> targets, HashSet<string> omitted)
    {
        if (before.Snapshot != partial.Snapshot || before.TestTree != partial.TestTree ||
            before.Target != partial.Target || !remaining.SequenceEqual(partial.EditedMethods) ||
            !RepositoryConstraints.Same(before.Assertions, partial.Assertions) ||
            before.Events.Length != partial.Events.Length) return false;
        var affected = before.Calls.Where(c => omitted.Contains(c.Method) || c.Caller != null && omitted.Contains(c.Caller))
            .Intersect(partial.Calls).Select(c => c.Test).ToHashSet();
        bool lost = false;
        foreach (var (a, b) in before.Events.Zip(partial.Events))
        {
            if (a.Id != b.Id || a.Changed != b.Changed || a.Relation != b.Relation ||
                a.Reactivated != b.Reactivated || a.Covered != b.Covered) return false;
            if (!targets.Contains(a.Id))
            {
                if (a != b) return false;
            }
            else if (b.Outcome != "passed")
            {
                if (a != b) return false;
                lost |= affected.Contains(a.Id);
            }
        }
        return lost;
    }
}
