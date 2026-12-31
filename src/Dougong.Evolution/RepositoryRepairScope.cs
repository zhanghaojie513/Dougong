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

    internal static HashSet<string> LostTargets(RepositoryTestReplay before, RepositoryTestReplay partial,
        string[] remaining, HashSet<string> targets, HashSet<string> omitted)
    {
        if (before.Snapshot != partial.Snapshot || before.TestTree != partial.TestTree ||
            before.Target != partial.Target || !remaining.SequenceEqual(partial.EditedMethods) ||
            !RepositoryConstraints.Same(before.Assertions, partial.Assertions) ||
            !RepositoryObservedRelations.Same(before.Relations, partial.Relations, compareActual: false) ||
            before.Events.Length != partial.Events.Length) return [];
        var originalRelations = before.Relations.ToDictionary(r => r.Test);
        var partialRelations = partial.Relations.ToDictionary(r => r.Test);
        var affected = before.Calls.Where(c => omitted.Contains(c.Method) || c.Caller != null && omitted.Contains(c.Caller))
            .Intersect(partial.Calls).Select(c => c.Test).ToHashSet();
        var lost = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (a, b) in before.Events.Zip(partial.Events))
        {
            if (a.Id != b.Id || a.Changed != b.Changed || a.Relation != b.Relation ||
                a.Reactivated != b.Reactivated || a.Covered != b.Covered) return [];
            if (!targets.Contains(a.Id))
            {
                if (a != b) return [];
            }
            else if (b.Outcome != "passed")
            {
                if (a != b) return [];
                if (originalRelations.TryGetValue(a.Id, out var relation) &&
                    relation.Actual != partialRelations[a.Id].Actual) return [];
                if (affected.Contains(a.Id)) lost.Add(a.Id);
            }
        }
        return lost;
    }

    internal static bool Coordinated(RepositoryTestReplay before, RepositoryTestReplay after,
        Dictionary<string, HashSet<string>> losses)
    {
        var connections = losses.ToDictionary(p => p.Key, _ => new HashSet<string>(StringComparer.Ordinal),
            StringComparer.Ordinal);
        foreach (var edge in before.Calls.Intersect(after.Calls).Where(c => c.Caller != null))
        {
            var caller = RepositoryObservedRelations.FileOf(edge.Caller!);
            var callee = RepositoryObservedRelations.FileOf(edge.Method);
            if (!losses.TryGetValue(caller, out var callerLoss) || !losses.TryGetValue(callee, out var calleeLoss) ||
                !callerLoss.Contains(edge.Test) || !calleeLoss.Contains(edge.Test))
                continue;
            connections[caller].Add(callee);
            connections[callee].Add(caller);
        }
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>([losses.Keys.First()]);
        while (pending.TryPop(out var file))
        {
            if (!reached.Add(file)) continue;
            foreach (var sibling in connections[file]) pending.Push(sibling);
        }
        return reached.Count == losses.Count;
    }

    internal static bool HasUnresolvedFailure(RepositoryTestReplay before, HashSet<string> targets,
        RepositoryInvocation[] targetCalls)
    {
        var touched = targetCalls.Select(c => c.Method)
            .Concat(targetCalls.Where(c => c.Caller != null).Select(c => c.Caller!))
            .Select(RepositoryObservedRelations.FileOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var calls = before.Calls.ToLookup(c => c.Test);
        return before.Events.Any(e => e.Outcome == "failed" && !targets.Contains(e.Id) &&
            (!calls.Contains(e.Id) || calls[e.Id].Any(c =>
                touched.Contains(RepositoryObservedRelations.FileOf(c.Method)) ||
                c.Caller != null && touched.Contains(RepositoryObservedRelations.FileOf(c.Caller)))));
    }
}
