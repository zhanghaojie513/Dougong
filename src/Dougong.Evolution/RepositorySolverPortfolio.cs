namespace Dougong.Evolution;

/// <summary>A complete, matched development comparison. Host charges include verification.</summary>
public sealed record RepositorySolverTrial(string Family, string[] Features, string Solver, bool Passed, long Tokens);

/// <summary>Choose before dispatch. Only use provisional evidence in isolated experiments.</summary>
public static class RepositorySolverPortfolio
{
    /// <summary>Keep the incumbent unless a change survives removal of any one source family.
    /// This stability check is not authorization to promote model-derived evidence.</summary>
    public static string Choose(string family, string[] features, string[] solvers,
        IEnumerable<RepositorySolverTrial> history)
    {
        var rows = history.Take(4097).ToArray();
        string winner = Explore(family, features, solvers, rows);
        if (winner == solvers[0]) return winner;
        var families = rows.GroupBy(r => r.Family, StringComparer.OrdinalIgnoreCase).ToArray();
        var support = families.Where(g => g.Any(r => r.Solver == winner && r.Passed)).ToArray();
        if (support.Length < 2 || families.Any(g =>
            g.Any(r => r.Solver == solvers[0] && r.Passed) && g.Any(r => r.Solver == winner && !r.Passed)))
            return solvers[0];
        foreach (var group in support)
        {
            var others = rows.Where(r => !string.Equals(r.Family, group.Key, StringComparison.OrdinalIgnoreCase));
            if (Explore(family, features, solvers, others) != winner) return solvers[0];
        }
        return winner;
    }

    /// <summary>Unconfirmed ranking for sandbox trials only. A single family may determine the result.</summary>
    public static string Explore(string family, string[] features, string[] solvers,
        IEnumerable<RepositorySolverTrial> history)
    {
        static bool Valid(string s) => !string.IsNullOrWhiteSpace(s) && s == s.Trim() && s.Length <= 256;
        static bool ValidFeatures(string[] f) => f is { Length: > 0 and <= 256 } && f.All(Valid);
        var rows = history.Take(4097).ToArray();
        if (!Valid(family) || !ValidFeatures(features) || solvers is not { Length: > 0 and <= 32 }
            || !solvers.All(Valid) || solvers.Distinct().Count() != solvers.Length || rows.Length > 4096
            || rows.Any(r => r is null || !Valid(r.Family) || !ValidFeatures(r.Features)
                || string.Equals(family, r.Family, StringComparison.OrdinalIgnoreCase)
                || !solvers.Contains(r.Solver) || r.Tokens <= 0))
            throw new InvalidDataException("Invalid or overlapping solver evidence.");
        if (rows.Length == 0) return solvers[0];

        var query = features.ToHashSet();
        var wins = solvers.ToDictionary(s => s, _ => 0m);
        var costs = solvers.ToDictionary(s => s, _ => 0m);
        foreach (var group in rows.GroupBy(r => r.Family, StringComparer.OrdinalIgnoreCase))
        {
            var set = group.First().Features.ToHashSet();
            if (group.Count() != solvers.Length || group.Select(r => r.Solver).Distinct().Count() != solvers.Length
                || group.Any(r => !set.SetEquals(r.Features)))
                throw new InvalidDataException("Unpaired solver trial.");
            // Each independent family has one vote plus its Jaccard similarity to the unseen task.
            var weight = 1m + (decimal)set.Intersect(query).Count() / set.Union(query).Count();
            foreach (var r in group)
            {
                if (r.Passed) wins[r.Solver] += weight;
                costs[r.Solver] += weight * r.Tokens;
            }
        }
        if (wins.Values.Max() == 0) return solvers[0];
        return solvers.OrderByDescending(s => wins[s]).ThenBy(s => costs[s]).First();
    }
}
