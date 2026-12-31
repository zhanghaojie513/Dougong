namespace Dougong.Evolution;

/// <summary>Two operands of an equality exercised by the repository. A sandbox may replay
/// the equality on new inputs after observing it in SeedTest. Digests must include types and
/// canonical values, and Input must include all relevant input state for both operands.
/// Paths contain the complete production dependency footprints, including the operand roots.
/// Origins identify input lineage. An empty or unobservable operand must not be reported.
/// </summary>
public sealed record RepositoryRelationObservation(string Test, string SeedTest, string Input, string Origin,
    string Subject, string Reference, string Actual, string Expected, string[] SubjectPath, string[] ReferencePath);

internal sealed class RepositoryObservedRelations
{
    internal const string Mismatch = "repository-relation-mismatch";

    internal HashSet<string> Targets { get; } = [];
    internal HashSet<string> ReferenceFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal static RepositoryRelationObservation[] Freeze(RepositoryTestReplay run)
    {
        static bool Valid(string? text) => !string.IsNullOrWhiteSpace(text) && text.Length <= 512 && text == text.Trim();
        if (run.Relations is not { Length: <= 4096 } ||
            run.Relations.Any(r => r is null || !Valid(r.Test) || !Valid(r.SeedTest) ||
                !Valid(r.Input) || !Valid(r.Origin) || !Valid(r.Actual) || !Valid(r.Expected)) ||
            run.Relations.DistinctBy(r => r.Test).Count() != run.Relations.Length)
            throw new InvalidDataException("Malformed repository relation observations.");
        if (run.Relations.Length == 0) return [];

        var events = run.Events.ToDictionary(e => e.Id);
        var methods = run.Calls.Select(c => (c.Test, c.Method)).ToHashSet();
        return run.Relations.Select(r =>
        {
            var subject = RepositoryCallEvidence.Edits(r.SubjectPath);
            var reference = RepositoryCallEvidence.Edits(r.ReferencePath);
            var matches = r.Actual == r.Expected;
            if (!events.TryGetValue(r.Test, out var sample) || sample.Relation == null || !sample.Covered ||
                sample.Outcome != (matches ? "passed" : "failed") ||
                sample.Failure != (matches ? "" : Mismatch) ||
                !events.TryGetValue(r.SeedTest, out var seed) || seed.Relation != null || seed.Changed ||
                !subject.Contains(r.Subject) || !reference.Contains(r.Reference) ||
                subject.Concat(reference).Any(m => !methods.Contains((r.Test, m))))
                throw new InvalidDataException("Unbound repository relation observation.");
            return r with { SubjectPath = subject, ReferencePath = reference };
        }).OrderBy(r => r.Test, StringComparer.Ordinal).ToArray();
    }

    private static bool SameObservation(RepositoryRelationObservation a, RepositoryRelationObservation b,
        bool compareActual, bool compareSubjectPath = true) =>
        a with { Actual = b.Actual, SubjectPath = b.SubjectPath, ReferencePath = b.ReferencePath } == b &&
        (!compareActual || a.Actual == b.Actual) &&
        (!compareSubjectPath || a.SubjectPath.SequenceEqual(b.SubjectPath)) &&
        a.ReferencePath.SequenceEqual(b.ReferencePath);

    internal static bool Same(RepositoryRelationObservation[] a, RepositoryRelationObservation[] b,
        bool compareActual = true) =>
        a.Length == b.Length && a.Zip(b).All(p => SameObservation(p.First, p.Second, compareActual));

    internal static async Task<RepositoryObservedRelations> DiscoverAsync(RepositoryTestReplay baseline,
        Func<string, Task<RepositoryTestReplay?>> suppress)
    {
        var result = new RepositoryObservedRelations();
        var events = baseline.Events.ToDictionary(e => e.Id);
        var calls = baseline.Calls.ToLookup(c => c.Test, c => c.Method);
        foreach (var group in baseline.Relations.GroupBy(r => events[r.Test].Relation))
        {
            var samples = group.ToArray();
            var shape = samples[0];
            var controls = samples.Where(r => r.Actual == r.Expected).ToArray();
            var failures = samples.Where(r => r.Actual != r.Expected).ToArray();
            var references = samples.SelectMany(r => r.ReferencePath).Select(FileOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (failures.Length == 0 || controls.Length < 2 ||
                samples.Select(r => r.Input).Distinct().Count() != samples.Length ||
                samples.Select(r => r.Origin).Distinct(StringComparer.OrdinalIgnoreCase).Count() != samples.Length ||
                controls.Select(r => r.Expected).Distinct().Count() < 2 ||
                events[shape.SeedTest] is not { Outcome: "passed", Covered: true, Reactivated: false } ||
                !calls[shape.SeedTest].Contains(shape.Subject) || !calls[shape.SeedTest].Contains(shape.Reference) ||
                samples.Any(r => r.SeedTest != shape.SeedTest || r.Subject != shape.Subject ||
                    r.Reference != shape.Reference || r.SubjectPath.Select(FileOf).Any(references.Contains)))
                continue;
            var probe = await suppress(shape.Subject);
            if (probe == null) continue;
            var observed = probe.Relations.ToDictionary(r => r.Test);
            bool Sensitive(RepositoryRelationObservation r) =>
                observed.TryGetValue(r.Test, out var p) &&
                SameObservation(r, p, compareActual: false, compareSubjectPath: false) &&
                p.SubjectPath.All(r.SubjectPath.Contains) &&
                r.Actual != p.Actual;
            if (!failures.All(Sensitive) || !controls.Any(Sensitive)) continue;
            result.Targets.UnionWith(failures.Select(r => r.Test));
            result.ReferenceFiles.UnionWith(references);
        }
        return result;
    }

    internal static string FileOf(string method) => method[..method.IndexOf(':')];
}
