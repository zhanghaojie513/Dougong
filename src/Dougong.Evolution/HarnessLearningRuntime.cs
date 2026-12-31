using System.Text.Json;

namespace Dougong.Evolution;

/// <summary>Canonical results for one input from the host sandbox. Roots identify shared
/// code/data ancestry. They must come from the host, never a proposed bundle.</summary>
public sealed record HarnessReference(string Expected, string[] Roots);
public sealed record HarnessBehaviorProbe(string Input, string Actual, string? OldExpectation,
    string[] TargetRoots, HarnessReference[] References);
public enum HarnessEvidenceState { Unknown, Preserved, Repaired, Regressed, Contradicted, Corroborated }
public enum HarnessOldExpectation { Unknown, Supported, Disputed }
public sealed record HarnessVerdict(HarnessEvidenceState State, HarnessOldExpectation OldExpectation);

/// <summary>Independent agreement on identical inputs. Repetitions do not create independent votes.</summary>
public static class HarnessCorrectness
{
    internal static HarnessBehaviorProbe[] Freeze(IReadOnlyList<HarnessBehaviorProbe> probes)
    {
        static bool Valid(string? s) => !string.IsNullOrWhiteSpace(s) && s.Length <= 256 && s == s.Trim();
        static bool Roots(string[]? values) => values is { Length: > 0 and <= 32 } && values.All(Valid);
        if (probes is null || probes.Count > 128 || probes.Any(p => p is null || !Valid(p.Input) ||
            !Valid(p.Actual) || p.OldExpectation != null && !Valid(p.OldExpectation) || !Roots(p.TargetRoots) ||
            p.References is not { Length: <= 16 } || p.References.Any(r => r is null || !Valid(r.Expected) || !Roots(r.Roots)))
            || probes.DistinctBy(p => p.Input).Count() != probes.Count)
            throw new InvalidDataException("Malformed behavioral evidence.");
        return probes.Select(p => p with { TargetRoots = [..p.TargetRoots],
            References = p.References.Select(r => r with { Roots = [..r.Roots] }).ToArray() }).ToArray();
    }

    public static HarnessVerdict Compare(HarnessBehaviorProbe[] before, HarnessBehaviorProbe[] after)
    {
        HarnessVerdict unknown = new(HarnessEvidenceState.Unknown, HarnessOldExpectation.Unknown);
        if (before is not { Length: >= 2 and <= 16 } || after?.Length != before.Length) return unknown;
        foreach (var probe in before.Concat(after)) Freeze([probe]);
        var first = before[0];
        // Bind every replay to the pre-candidate input, references, ancestry and original assertion.
        string Contract(HarnessBehaviorProbe p) => JsonSerializer.Serialize(p with { Actual = "" });
        var contract = Contract(first);
        if (before.Concat(after).Any(p => Contract(p) != contract) ||
            before.Any(p => p.Actual != first.Actual) || after.Any(p => p.Actual != after[0].Actual)) return unknown;
        static bool Separate(string[] a, string[] b) => !a.Intersect(b, StringComparer.OrdinalIgnoreCase).Any();
        var refs = first.References.Where(r => Separate(r.Roots, first.TargetRoots)).ToArray();
        if (refs.Length < 2 || refs.Any(r => r.Expected != refs[0].Expected) ||
            !refs.Any(a => refs.Any(b => Separate(a.Roots,b.Roots)))) return unknown;
        var expected = refs[0].Expected;
        var state = (first.Actual == expected, after[0].Actual == expected) switch
        {
            (true,true) => HarnessEvidenceState.Preserved,
            (true,false) => HarnessEvidenceState.Regressed,
            (false,true) => HarnessEvidenceState.Repaired,
            _ => HarnessEvidenceState.Contradicted
        };
        return new(state, first.OldExpectation == null ? HarnessOldExpectation.Unknown :
            first.OldExpectation == expected ? HarnessOldExpectation.Supported : HarnessOldExpectation.Disputed);
    }
}

/// <summary>One development attempt. No prompts, test bodies, holdout scores or model rationales.</summary>
public sealed record HarnessExperience(string Id, string Family, string Strategy, HarnessEvidenceState State,
    long? OriginalTokens, long? CandidateTokens, long? LearningTokens, long InputUnits = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Intervention = null);
public sealed record HarnessAdvice(string Strategy, int Families, decimal NetTokens, bool Retired);

/// <summary>Bounded local memory. Only independently witnessed or dual-channel improvements can earn advice.
/// A regression removes a strategy from consideration. Missing prices cannot count as savings.</summary>
public sealed class HarnessLearningRuntime
{
    private readonly string path;
    private const int Capacity = 256;
    public HarnessLearningRuntime(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        path = Path.Combine(Directory.CreateDirectory(directory).FullName, "experience.json");
    }

    private static void Validate(HarnessExperience e)
    {
        if (e == null || new[]{e.Id,e.Family,e.Strategy}.Any(s => string.IsNullOrWhiteSpace(s) ||
            s.Length > 256 || s != s.Trim()) || !Enum.IsDefined(e.State) || e.OriginalTokens < 0 ||
            e.CandidateTokens < 0 || e.LearningTokens < 0 || e.InputUnits < 0 || e.Intervention is {} key && (key.Length != 64 || !key.All(char.IsAsciiHexDigit))) throw new InvalidDataException("Invalid learning receipt.");
    }

    public async Task<HarnessExperience[]> ReadAsync(CancellationToken ct = default)
    {
        byte[] bytes;
        try { bytes = await HarnessFiles.ReadBounded(path, 2*1024*1024, ct); }
        catch (FileNotFoundException) { return []; }
        var rows = JsonSerializer.Deserialize<HarnessExperience[]>(bytes, HarnessBundleRules.Json);
        if (rows is null || rows.Length > Capacity) throw new InvalidDataException("Invalid memory.");
        foreach (var row in rows) Validate(row);
        if (rows.DistinctBy(r => r.Id).Count() != rows.Length) throw new InvalidDataException("Duplicate receipt.");
        return rows;
    }

    public async Task RecordAsync(HarnessExperience receipt, CancellationToken ct = default)
    {
        Validate(receipt);
        using var lease = await HarnessFiles.Lock(path + ".lock",ct);
        var rows = await ReadAsync(ct);
        if (rows.FirstOrDefault(r => r.Id == receipt.Id) is { } prior)
        {
            if (prior != receipt) throw new InvalidDataException("Changed receipt.");
            return;
        }
        await HarnessFiles.Publish(path, rows.Append(receipt).TakeLast(Capacity).ToArray(), ct);
    }

    internal async Task<bool> IsRetiredAsync(string key, CancellationToken ct) =>
        (await ReadAsync(ct)).Any(r => r.Intervention == key &&
            r.State is HarnessEvidenceState.Regressed or HarnessEvidenceState.Contradicted);

    /// <summary>Exploratory dispatch only. Sample each available format once, then minimize
    /// paid tokens per retained input unit. Failed edits stay in the numerator. Preservation is not a positive repair reward.</summary>
    public async Task<string> SelectExperimentAsync(string family, string[] formats, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(family);
        if (formats is not { Length: >= 1 and <= 32 } || formats.Any(string.IsNullOrWhiteSpace) ||
            formats.Distinct().Count() != formats.Length) throw new ArgumentException("Invalid formats.");
        var history = await ReadAsync(ct);
        var eligible = formats.Where(f => !history.Any(h => h.Strategy == f &&
            h.State is HarnessEvidenceState.Regressed or HarnessEvidenceState.Contradicted)).ToArray();
        if (eligible.Length == 0) throw new InvalidOperationException("All experimental strategies retired.");
        var rows = history.Where(h => !StringComparer.OrdinalIgnoreCase.Equals(family,h.Family)).ToArray();
        return eligible.OrderBy(f =>
        {
            var attempts = rows.Where(r => r.Strategy == f).ToArray();
            if (attempts.Length == 0) return -1m;
            if (attempts.Any(r => r.CandidateTokens == null || r.LearningTokens == null || r.InputUnits <= 0))
                return decimal.MaxValue;
            var retained = attempts.Where(r => r.State is HarnessEvidenceState.Preserved or
                HarnessEvidenceState.Repaired or HarnessEvidenceState.Corroborated).Sum(r => (decimal)r.InputUnits);
            return retained == 0 ? decimal.MaxValue :
                attempts.Sum(r => (decimal)r.CandidateTokens!.Value + r.LearningTokens!.Value) / retained;
        }).First();
    }

    public async Task<HarnessAdvice[]> AdviseAsync(string family, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(family);
        var rows = await ReadAsync(ct);
        var unassigned = rows.Where(r => r.Strategy == "Unassigned").ToArray();
        var debt = unassigned.Sum(r => (decimal)(r.LearningTokens ?? 0));
        List<HarnessAdvice> advice = [];
        foreach (var group in rows.GroupBy(r => r.Strategy))
        {
            var other = group.Where(r => !StringComparer.OrdinalIgnoreCase.Equals(family,r.Family)).ToArray();
            var families = other.GroupBy(r => r.Family,StringComparer.OrdinalIgnoreCase).ToArray();
            if (group.Any(r => r.State is HarnessEvidenceState.Regressed or HarnessEvidenceState.Contradicted))
            {
                advice.Add(new(group.Key,group.Select(r => r.Family).Distinct(StringComparer.OrdinalIgnoreCase).Count(),0,true));
                continue;
            }
            if (unassigned.Any(r => r.LearningTokens == null) || families.Length < 2 || other.Any(r => r.Family == "unclassified") || other.Any(r => r.OriginalTokens is null || r.CandidateTokens is null ||
                r.LearningTokens is null)) continue;
            // Unknown outcomes cost tokens but never pay a dividend. Require positive net
            // savings even after removing the largest contributor, and no losing family.
            var net = families.Select(f => f.Sum(r =>
                (r.State is HarnessEvidenceState.Repaired or HarnessEvidenceState.Corroborated ? (decimal)r.OriginalTokens!.Value : 0m)
                - r.CandidateTokens!.Value - r.LearningTokens!.Value)).ToArray();
            if (net.Min() > 0 && net.Sum() - net.Max() > debt)
                advice.Add(new(group.Key,families.Length,net.Sum()-debt,false));
        }
        return advice.OrderByDescending(a => a.Retired).ThenByDescending(a => a.NetTokens).ToArray();
    }
}
