namespace Dougong.Evolution;

/// <summary>A previous test method and its issue similarity features, derived before the target revision.</summary>
public sealed record RepositoryTestEdit(double[] Features, bool Changed);

/// <summary>Ranks potential contract changes for review only. Never suppresses or rewrites a failing test.</summary>
public sealed class RepositoryTestHistory
{
    /// <summary>Selected feature or null when training cannot improve over flagging everything.</summary>
    public int? Feature { get; }
    /// <summary>Learned boundary on the selected feature.</summary>
    public double? Threshold { get; }
    private readonly int _dimensions;

    /// <summary>Fit a single split maximizing F1 for historical edits. The host supplies only ancestral examples.</summary>
    public RepositoryTestHistory(IEnumerable<RepositoryTestEdit> examples)
    {
        var rows = examples.Take(100001).ToArray();
        if (rows.Length == 0) return;
        _dimensions = rows[0]?.Features?.Length ?? 0;
        if (rows.Length > 100000 || _dimensions is < 1 or > 64
            || rows.Any(r => r?.Features?.Length != _dimensions || !r.Features.All(double.IsFinite)))
            throw new InvalidDataException("Invalid test history.");
        int positives = rows.Count(r => r.Changed);
        double best = 2d * positives / (rows.Length + positives);
        for (int j = 0; j < _dimensions; j++)
        {
            int matched = 0, seen = 0;
            foreach (var group in rows.GroupBy(r => r.Features[j]).OrderByDescending(g => g.Key))
            {
                seen += group.Count();
                matched += group.Count(r => r.Changed);
                double score = 2d * matched / (seen + positives);
                if (score <= best) continue;
                best = score;
                Feature = j;
                Threshold = group.Key;
            }
        }
    }

    /// <summary>Returns null for insufficient evidence. A positive result predicts edits, not incorrectness.</summary>
    public bool? PredictEdit(double[] features)
    {
        if (Feature is not int index) return null;
        if (features is null || features.Length != _dimensions || !features.All(double.IsFinite))
            throw new InvalidDataException("Feature schema mismatch.");
        return features[index] >= Threshold;
    }
}
