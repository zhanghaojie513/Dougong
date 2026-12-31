namespace Dougong.Evolution;

/// <summary>Host-verified aligned sequences. Reference and Before are available at inference.</summary>
public sealed record RepositoryAlignment(string[] Reference, string[] Before, string[] After);

/// <summary>
/// Induces a copy program per sequence length. A column may copy any input column
/// consistent with every demonstration. Conflicts and ambiguous predictions abstain.
/// The host must independently validate the reconstructed artifact before use.
/// </summary>
public sealed class RepositoryColumnLearner
{
    private readonly Dictionary<int, HashSet<int>[]> programs = [];

    public RepositoryColumnLearner(IEnumerable<RepositoryAlignment> examples)
    {
        foreach (var e in examples)
        {
            int n = e.Reference.Length;
            if (!Valid(e.Reference, n) || !Valid(e.Before, n) || !Valid(e.After, n)
                || e.Before.SequenceEqual(e.After))
                throw new ArgumentException("Expected aligned, changed sequences.", nameof(examples));

            if (!programs.TryGetValue(n, out var columns))
                programs[n] = columns = Enumerable.Range(0, n)
                    .Select(_ => Enumerable.Range(0, 2 * n).ToHashSet()).ToArray();

            string[] inputs = [.. e.Reference, .. e.Before];
            for (int i = 0; i < n; i++)
                columns[i].RemoveWhere(j => inputs[j] != e.After[i]);
        }
    }

    public string[]? Predict(string[] reference, string[] before)
    {
        int n = reference.Length;
        if (!programs.TryGetValue(n, out var columns) || !Valid(reference, n) || !Valid(before, n))
            return null;
        string[] inputs = [.. reference, .. before];
        var result = new string[n];
        for (int i = 0; i < n; i++)
        {
            var values = columns[i].Select(j => inputs[j]).Distinct().Take(2).ToArray();
            if (values.Length != 1) return null;
            result[i] = values[0];
        }
        return result.SequenceEqual(before) ? null : result;
    }

    private static bool Valid(string[] values, int n) =>
        n is > 0 and <= 64 && values.Length == n && values.All(v => v is { Length: > 0 and <= 1024 });
}
