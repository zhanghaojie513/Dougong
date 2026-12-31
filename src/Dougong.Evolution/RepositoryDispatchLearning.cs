namespace Dougong.Evolution;

/// <summary>One sandbox dispatch. Retained denotes stable behavior on original tests only.</summary>
public sealed record RepositoryDispatchObservation(string Family, string Solver, long? Tokens, bool Retained);

/// <summary>Online selection using only outcomes from the dispatched solver, without paired exploration calls.</summary>
public static class RepositoryDispatchLearning
{
    /// <summary>Experimental upper confidence bound on retained candidates per token.
    /// Unmetered histories disable switching. Never use retention to certify correctness.</summary>
    public static string Choose(string family, string[] solvers, RepositoryDispatchObservation[] history)
    {
        static bool Valid(string s) => !string.IsNullOrWhiteSpace(s) && s == s.Trim();
        if (!Valid(family) || solvers is not { Length: > 0 and <= 32 }
            || !solvers.All(Valid) || solvers.Distinct().Count() != solvers.Length
            || history is null || history.Length > 4096
            || history.Any(r => r is null || !Valid(r.Family) || !solvers.Contains(r.Solver)
                || r.Tokens is <= 0 || string.Equals(r.Family, family, StringComparison.OrdinalIgnoreCase))
            || history.DistinctBy(r => r.Family, StringComparer.OrdinalIgnoreCase).Count() != history.Length)
            throw new InvalidDataException("Invalid or overlapping dispatch evidence.");
        if (history.Any(r => !r.Tokens.HasValue)) return solvers[0];
        double Score(string solver)
        {
            var trials = history.Where(r => r.Solver == solver).ToArray();
            if (trials.Length == 0) return double.PositiveInfinity;
            double bonus = Math.Sqrt(2 * Math.Log(history.Length + 1) * trials.Length);
            return (trials.Count(r => r.Retained) + bonus) / trials.Sum(r => (double)r.Tokens!.Value);
        }
        return solvers.OrderByDescending(Score).First();
    }
}
