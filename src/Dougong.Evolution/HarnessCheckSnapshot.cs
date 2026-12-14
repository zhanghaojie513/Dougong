namespace Dougong.Evolution;

/// <summary>A host-verified set of checks bound to one edit. Install only after the source commit succeeds.</summary>
public sealed class HarnessCheckSnapshot
{
    public string SourceHash { get; }
    public IReadOnlyList<HarnessCheckResult> Checks { get; }

    public HarnessCheckSnapshot(string sourceHash, IEnumerable<HarnessCheckResult> checks)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceHash);
        ArgumentNullException.ThrowIfNull(checks);
        var items = checks.ToArray();
        if (items.Length == 0 || items.Any(c => c is null || string.IsNullOrWhiteSpace(c.Name)
            || string.IsNullOrWhiteSpace(c.EvidenceId)) || items.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count() != items.Length)
            throw new InvalidDataException("Expected distinct named checks with host evidence.");
        SourceHash = sourceHash;
        Checks = Array.AsReadOnly(items);
    }

    /// <summary>Missing checks and lost passes block replacement, even if the total score increases.</summary>
    public IReadOnlyList<string> RegressionsIn(HarnessCheckSnapshot proposed)
    {
        ArgumentNullException.ThrowIfNull(proposed);
        var next = proposed.Checks.ToDictionary(c => c.Name, StringComparer.Ordinal);
        return Checks.Where(c => !next.TryGetValue(c.Name, out var found) || c.Passed && !found.Passed)
            .Select(c => c.Name).ToArray();
    }
}
