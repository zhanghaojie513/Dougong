namespace Dougong.Evolution;

/// <summary>Configuration for multi-candidate generation and Pareto-optimal candidate selection.</summary>
public sealed record HarnessTournamentOptions
{
    public int CandidateCount { get; init; } = 3;
    public long TotalMaxTokens { get; init; } = 300_000;
    public decimal QualityWeight { get; init; } = 1.0m;
    public decimal DurationPenaltyWeight { get; init; } = 0.15m;
    public decimal TokenPenaltyWeight { get; init; } = 0.15m;
    public decimal DiffLinePenaltyWeight { get; init; } = 0.0005m;
}

/// <summary>Auditable multi-objective metrics for one tournament candidate.</summary>
public sealed record HarnessCandidateScore(
    string CandidateId,
    bool PassedAllGates,
    decimal DevelopmentQualityGain,
    decimal HoldoutQualityGain,
    decimal DurationRatio,
    decimal TokenRatio,
    int DiffLines,
    decimal CompositeScore,
    bool ParetoDominated,
    string Summary);

/// <summary>Outcome of Pareto multi-candidate selection.</summary>
public sealed record HarnessTournamentResult<TCandidate>(
    TCandidate? Winner,
    HarnessCandidateScore? WinnerScore,
    IReadOnlyList<HarnessCandidateScore> Scores,
    string Reason);

/// <summary>
/// Selects the best passing candidate across quality gain, latency ratio, token ratio, and change size.
/// Rejects any candidate that failed gates, eliminates Pareto-dominated passing solutions, and ranks the
/// Pareto frontier by weighted composite score with deterministic tie-breaking.
/// </summary>
public static class HarnessParetoTournament
{
    public static void ValidateOptions(HarnessTournamentOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.CandidateCount is < 1 or > 8 || options.TotalMaxTokens <= 0
            || options.QualityWeight <= 0 || options.DurationPenaltyWeight < 0
            || options.TokenPenaltyWeight < 0 || options.DiffLinePenaltyWeight < 0)
            throw new ArgumentException("Invalid tournament options.", nameof(options));
    }

    public static HarnessTournamentResult<TCandidate> SelectBest<TCandidate>(
        IReadOnlyList<(TCandidate Candidate, HarnessCandidateScore Metrics)> candidates,
        HarnessTournamentOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        options ??= new HarnessTournamentOptions();
        ValidateOptions(options);

        if (candidates.Count == 0)
            return new(default, null, [], "No candidates evaluated.");

        var scored = new HarnessCandidateScore[candidates.Count];
        var passingIndices = new List<int>();
        for (var i = 0; i < candidates.Count; i++)
        {
            var m = candidates[i].Metrics;
            var composite = m.PassedAllGates ? ComputeCompositeScore(m, options) : decimal.MinValue;
            scored[i] = m with { CompositeScore = composite, ParetoDominated = false };
            if (m.PassedAllGates) passingIndices.Add(i);
        }

        if (passingIndices.Count == 0)
            return new(default, null, Array.AsReadOnly(scored), "No candidate cleared all validation and behavior gates.");

        // Mark passing candidates strictly dominated on all four objectives.
        foreach (var b in passingIndices)
        {
            foreach (var a in passingIndices)
            {
                if (a == b) continue;
                if (Dominates(scored[a], scored[b]))
                {
                    scored[b] = scored[b] with { ParetoDominated = true };
                    break;
                }
            }
        }

        var frontier = passingIndices.Where(i => !scored[i].ParetoDominated).ToArray();
        if (frontier.Length == 0) frontier = passingIndices.ToArray();

        var winnerIdx = frontier
            .OrderByDescending(i => scored[i].CompositeScore)
            .ThenByDescending(i => scored[i].HoldoutQualityGain)
            .ThenByDescending(i => scored[i].DevelopmentQualityGain)
            .ThenBy(i => scored[i].DiffLines)
            .ThenBy(i => scored[i].TokenRatio)
            .ThenBy(i => scored[i].DurationRatio)
            .ThenBy(i => i)
            .First();

        var winnerScore = scored[winnerIdx];
        var reason = $"Selected Pareto-optimal candidate '{winnerScore.CandidateId}' ({frontier.Length} on frontier out of {passingIndices.Count} passing / {candidates.Count} total; composite={winnerScore.CompositeScore:F4}).";
        return new(candidates[winnerIdx].Candidate, winnerScore, Array.AsReadOnly(scored), reason);
    }

    public static int CountDiffLines(string? diff)
    {
        if (string.IsNullOrEmpty(diff)) return 0;
        var count = 0;
        foreach (var line in diff.Split('\n'))
        {
            if (line.Length == 0) continue;
            if ((line[0] == '+' && !line.StartsWith("+++", StringComparison.Ordinal))
                || (line[0] == '-' && !line.StartsWith("---", StringComparison.Ordinal)))
                count++;
        }
        return count;
    }

    private static decimal ComputeCompositeScore(HarnessCandidateScore m, HarnessTournamentOptions o) =>
        o.QualityWeight * (m.DevelopmentQualityGain + m.HoldoutQualityGain)
        - o.DurationPenaltyWeight * Math.Max(0m, m.DurationRatio - 1m)
        - o.TokenPenaltyWeight * Math.Max(0m, m.TokenRatio - 1m)
        - o.DiffLinePenaltyWeight * Math.Max(0, m.DiffLines);

    private static bool Dominates(HarnessCandidateScore a, HarnessCandidateScore b)
    {
        var noWorse = a.DevelopmentQualityGain >= b.DevelopmentQualityGain
            && a.HoldoutQualityGain >= b.HoldoutQualityGain
            && a.DurationRatio <= b.DurationRatio
            && a.TokenRatio <= b.TokenRatio
            && a.DiffLines <= b.DiffLines;
        if (!noWorse) return false;
        return a.DevelopmentQualityGain > b.DevelopmentQualityGain
            || a.HoldoutQualityGain > b.HoldoutQualityGain
            || a.DurationRatio < b.DurationRatio
            || a.TokenRatio < b.TokenRatio
            || a.DiffLines < b.DiffLines;
    }
}
