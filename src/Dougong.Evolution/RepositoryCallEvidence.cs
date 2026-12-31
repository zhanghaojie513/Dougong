namespace Dougong.Evolution;

/// <summary>A method reached during a test. Qualified names use repository path:symbol.
/// Caller is null for a method observation, or another production symbol for a direct edge.</summary>
public sealed record RepositoryInvocation(string Test, string Method, string? Caller = null);

/// <summary>Optional sandbox capability. Suppress one method in an isolated copy without editing
/// callers or tests. Null means unavailable. The replay Change must be "suppress:" + method.</summary>
public interface IRepositoryInterventionSandbox : IRepositorySandbox
{
    Task<RepositoryTestReplay?> SuppressAsync(HarnessEvaluationTask task, string method, CancellationToken ct);
}

internal static class RepositoryCallEvidence
{
    private static bool Valid(string? name) => name is { Length: > 2 and <= 512 } &&
        name.IndexOf(':') is > 0 and var split && split == name.LastIndexOf(':') && split < name.Length - 1 &&
        name == name.Trim() && !name.StartsWith('/') && !name.Contains('\\') &&
        !name[..split].Split('/').Any(part => part is "" or "." or "..");

    internal static string[] Edits(string[] methods)
    {
        if (methods is not { Length: <= 128 } || methods.Any(m => !Valid(m)) ||
            methods.Distinct().Count() != methods.Length)
            throw new InvalidDataException("Invalid declaration manifest.");
        return methods.Order(StringComparer.Ordinal).ToArray();
    }

    internal static bool Reached(RepositoryInvocation[] calls, string[] methods)
    {
        var covered = calls.Select(c => c.Method).Concat(calls.Select(c => c.Caller)).ToHashSet();
        return methods.Length > 0 && methods.All(covered.Contains);
    }

    internal static RepositoryInvocation[] Freeze(RepositoryInvocation[] calls, RepositoryEvent[] events)
    {
        if (calls is not { Length: <= 100000 }) throw new InvalidDataException("Invalid call collection.");
        if (calls.Length == 0) return [];
        var ids = events.Where(e => e.Covered && e.Outcome != "skipped").Select(e => e.Id).ToHashSet();
        if (calls.Any(c => c == null || !ids.Contains(c.Test) || !Valid(c.Method) ||
              c.Caller != null && (!Valid(c.Caller) || c.Caller.Split(':')[0] == c.Method.Split(':')[0])) ||
            calls.Distinct().Count() != calls.Length)
            throw new InvalidDataException("Unbound or ambiguous repository invocation.");
        return calls.OrderBy(c => c.Test, StringComparer.Ordinal).ThenBy(c => c.Method, StringComparer.Ordinal)
            .ThenBy(c => c.Caller, StringComparer.Ordinal).ToArray();
    }

    internal sealed record Discovery(HashSet<RepositoryInvocation> Guards, HashSet<RepositoryInvocation> Targets);

    internal static async Task<Discovery> DiscoverAsync(RepositoryTestReplay baseline,
        Func<string, Task<RepositoryTestReplay?>> suppress)
    {
        var events = baseline.Events.ToDictionary(e => e.Id);
        bool Regression(string id) => events[id] is
        { Outcome: "failed", Reactivated: true, Failure: "AssertionError", Relation: null };
        bool Guard(string id) => events[id] is
        { Outcome: "passed", Changed: false, Reactivated: false, Relation: null };
        var candidates = baseline.Calls.GroupBy(c => c.Method)
            .Where(g => g.Any(c => Guard(c.Test)) && g.Any(c => c.Caller != null || Regression(c.Test)))
            .OrderByDescending(g => g.Any(c => Regression(c.Test)))
            .ThenByDescending(g => g.Count(c => c.Caller != null))
            .ThenBy(g => g.Key, StringComparer.Ordinal).Take(5);
        Discovery result = new([], []);
        foreach (var group in candidates)
        {
            var control = await suppress(group.Key);
            if (control == null) continue;
            var observed = control.Events.ToDictionary(e => e.Id);
            var reached = control.Calls.ToHashSet();
            // A crash, skip or disappearing path is not proof of an asserted business outcome.
            var traced = group.Where(c => c.Caller != null).Select(c => c.Test).ToHashSet();
            // An unqualified observation must not bypass a known caller mismatch.
            var paths = group.Where(c => c.Caller != null || !traced.Contains(c.Test)).ToArray();
            var sensitive = paths.Where(c => Guard(c.Test) && reached.Contains(c) &&
                observed[c.Test] is { Outcome: "failed", Failure: "AssertionError" }).ToArray();
            if (sensitive.Length == 0) continue;
            result.Guards.UnionWith(sensitive);
            foreach (var c in paths.Where(c => Regression(c.Test)))
                if (sensitive.Any(g => g.Caller == c.Caller)) result.Targets.Add(c);
        }
        return result;
    }
}
