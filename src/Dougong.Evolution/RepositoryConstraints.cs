namespace Dougong.Evolution;

/// <summary>One host-extracted assertion on an exact invocation. Input includes receiver state and
/// environment. Origins include shared fixtures, source ancestry and generated data, excluding
/// the target itself. Expectations computed by the target must include its origin.</summary>
public sealed record RepositoryAssertion(string Test, string Input, string Expected, string[] Origins)
{
    /// <summary>Exact production method called at this assertion site, when traced.</summary>
    public string? Method { get; init; }
    /// <summary>Original failure fingerprint, only when this assertion was the failing site.</summary>
    public string? Failure { get; init; }
}
public sealed record RepositoryConstraint(string Test, string Input, HarnessOldExpectation Expectation);

public static class RepositoryConstraints
{
    internal static RepositoryAssertion[] Freeze(RepositoryAssertion[] rows)
    {
        static bool Valid(string? s) => !string.IsNullOrWhiteSpace(s) && s.Length <= 512 && s == s.Trim();
        if (rows is null || rows.Length > 4096 || rows.Any(a => a is null || !Valid(a.Test) ||
            !Valid(a.Input) || !Valid(a.Expected) || a.Method != null && !Valid(a.Method) || a.Failure != null && !Valid(a.Failure) || a.Origins is not { Length: > 0 and <= 32 } ||
            a.Origins.Any(o => !Valid(o))) ||
            rows.DistinctBy(a => (a.Test, a.Input)).Count() != rows.Length)
            throw new InvalidDataException("Malformed repository assertions.");
        return rows.Select(a => a with
        {
            Origins = a.Origins.Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.Ordinal).ToArray()
        })
            .OrderBy(a => a.Test, StringComparer.Ordinal).ThenBy(a => a.Input, StringComparer.Ordinal).ToArray();
    }

    internal static bool Same(RepositoryAssertion[] a, RepositoryAssertion[] b) =>
        a.Length == b.Length && a.Zip(b).All(p => p.First with { Origins = p.Second.Origins } == p.Second
            && p.First.Origins.SequenceEqual(p.Second.Origins));

    /// <summary>Leave the assertion under review and its entire lineage out of the vote.
    /// Disagreement, missing provenance or unstable observations cannot waive an old test.</summary>
    public static RepositoryConstraint[] Assess(string target, RepositoryAssertion[] first, RepositoryAssertion[] second)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        var rows = Freeze(first);
        var stable = Same(rows, Freeze(second));
        var groups = rows.ToLookup(r => (r.Method, r.Input));
        return rows.Select(row =>
        {
            var state = HarnessOldExpectation.Unknown;
            var group = groups[(row.Method, row.Input)];
            if (stable && group.Count() is >= 3 and <= 128)
            {
                var excluded = new HashSet<string>(row.Origins, StringComparer.OrdinalIgnoreCase) { target };
                var others = group.Where(x => x.Test != row.Test && !excluded.Overlaps(x.Origins)).ToArray();
                if (others.Length >= 2 && others.All(x => x.Expected == others[0].Expected) &&
                    others.Any(x => others.Any(y => !x.Origins.Intersect(y.Origins, StringComparer.OrdinalIgnoreCase).Any())))
                    state = others[0].Expected == row.Expected ? HarnessOldExpectation.Supported : HarnessOldExpectation.Disputed;
            }
            return new RepositoryConstraint(row.Test, row.Input, state);
        }).ToArray();
    }
}
