using Site = Dougong.Evolution.RepositoryUpstream.Site;

namespace Dougong.Evolution;

internal static class RepositoryProtection
{
    internal static Site[] Required(Site[] sites, RepositoryCallGraph.Edge[] direct,
        RepositoryEditBoundary.Resolution boundary)
    {
        // With no unique target, every possible choice needs independent preservation cases.
        // Even a selected declaration may be a dependency of a different candidate.
        bool IsTarget(Site site) => boundary.Mode != "single-choice" && boundary.Allowed.Any(d =>
            d.Path == site.Path && d.Name == site.Name && d.StartLine == site.Line);
        return sites.Where(s => !IsTarget(s)).Concat(direct.Select(e => e.Callee))
            .Distinct().OrderBy(s => s.Path, StringComparer.Ordinal).ThenBy(s => s.Line).ToArray();
    }

    internal static void Verify(SdkPatchValidationPlan plan, Site[] required)
    {
        var covered = plan.NonTargetChecks.Select(c => c.Protects).ToHashSet();
        var missing = required.Where(s => !covered.Contains(s)).ToArray();
        if (missing.Length > 0)
            throw new InvalidDataException("Missing protected behavior checks for " +
                string.Join(", ", missing.Select(s => $"{s.Path}@{s.Line} {s.Name}")));
    }
}
