namespace Dougong.Evolution;

/// <summary>Host observations from unchanged, pre-existing tests. Coverage means the test called the target.</summary>
public sealed record RepositoryTestObservation(string Test, string Outcome, bool Covered);

/// <summary>Distinguishes preservation from observed repairs. Neither authorizes automatic promotion.</summary>
public sealed record RepositoryBehaviorVerdict(bool Preserved, string[] Recovered);

/// <summary>A cost comparison of two dispatch formats on the same task. Includes retries.</summary>
public sealed record RepositoryDispatchPair(string Family, long DirectTokens, long AlternativeTokens,
    bool DirectPreserved, bool AlternativePreserved);

/// <summary>Conservative decisions based on repeatable host observations, independent of model judgments.</summary>
public static class RepositoryBehavior
{
    /// <summary>Compare two runs each of the original and patch, rejecting changed coverage and unstable results.</summary>
    public static RepositoryBehaviorVerdict Compare(RepositoryTestObservation[][] runs)
    {
        RepositoryBehaviorVerdict reject = new(false, []);
        if (runs is not { Length: 4 } || runs.Any(r => r is not { Length: > 0 and <= 100000 }
            || r.Any(o => o is null || string.IsNullOrWhiteSpace(o.Test)
                || o.Outcome is not ("passed" or "failed" or "skipped"))
            || r.DistinctBy(o => o.Test).Count() != r.Length)) return reject;
        var sorted = runs.Select(r => r.OrderBy(o => o.Test, StringComparer.Ordinal).ToArray()).ToArray();
        if (!sorted[0].SequenceEqual(sorted[1]) || !sorted[2].SequenceEqual(sorted[3])
            || sorted[0].Length != sorted[2].Length
            || !sorted[0].Any(o => o.Covered && o.Outcome == "passed")) return reject;
        List<string> recovered = [];
        foreach (var (before, after) in sorted[0].Zip(sorted[2]))
        {
            if (before.Test != after.Test || before.Covered != after.Covered) return reject;
            if (before.Outcome == after.Outcome) continue;
            if (!before.Covered || before.Outcome != "failed" || after.Outcome != "passed") return reject;
            recovered.Add(before.Test);
        }
        return new(true, recovered.ToArray());
    }

    /// <summary>Sandbox only. Require savings after removing any family and accounting for outstanding
    /// exploration cost. A cheaper format is not evidence that it solves more tasks.</summary>
    public static bool PreferAlternative(string family, RepositoryDispatchPair[] history,
        long outstandingTokens, int remainingTasks)
    {
        if (string.IsNullOrWhiteSpace(family) || history is not { Length: >= 2 and <= 4096 }
            || outstandingTokens < 0 || remainingTasks <= 0
            || history.Any(p => p is null || string.IsNullOrWhiteSpace(p.Family)
                || p.Family.Trim() != p.Family || string.Equals(family.Trim(), p.Family, StringComparison.OrdinalIgnoreCase)
                || p.DirectTokens <= 0 || p.AlternativeTokens <= 0
                || !p.DirectPreserved || !p.AlternativePreserved)
            || history.DistinctBy(p => p.Family, StringComparer.OrdinalIgnoreCase).Count() != history.Length)
            return false;
        var savings = history.Select(p => (decimal)p.DirectTokens - p.AlternativeTokens).ToArray();
        return (savings.Sum() - savings.Max()) * remainingTasks > (decimal)outstandingTokens * (history.Length - 1);
    }
}
