using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dougong.Evolution;

/// <summary>Externally sourced, ordered behavioral observations. The first two rows are public,
/// the next six are development probes, and all remaining rows are reserved for scoring.</summary>
public sealed record HarnessIndependentEvidence(string Id, string Source, string Requirement, HarnessBehavior[] Cases);

/// <summary>Blind agreement with external observations. Abstentions never count as successes.</summary>
public sealed record HarnessAgreement(int Matched, int Contradicted, int Abstained);

public sealed partial class HarnessProjectCatalog
{
    /// <summary>Pin the digest outside the model's workspace. A hash authenticates bytes against that
    /// pin, not their origin. Only approve independently collected examples from a trusted source.</summary>
    public static HarnessProjectCatalog WithIndependentScoring(IEnumerable<HarnessProject> tasks,
        ReadOnlySpan<byte> evidence, string approvedSha256, CancellationToken ct = default, bool structuralReview = false)
        => WithIndependentScoring(tasks, evidence, approvedSha256, structuralReview, 2, ct);

    /// <summary>Use revision 1 only when replaying the original structural checks.</summary>
    public static HarnessProjectCatalog WithIndependentScoring(IEnumerable<HarnessProject> tasks,
        ReadOnlySpan<byte> evidence, string approvedSha256, bool structuralReview, int structuralRevision,
        CancellationToken ct = default)
    {
        if (structuralRevision is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(structuralRevision));
        if (evidence.Length is 0 or > 16777216 ||
            Convert.ToHexString(SHA256.HashData(evidence)) != approvedSha256)
            throw new InvalidDataException("Independent evidence pin mismatch.");
        var rows = JsonSerializer.Deserialize<HarnessIndependentEvidence[]>(evidence,
            new JsonSerializerOptions { AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow });
        if (rows is not { Length: >= 1 and <= 128 }) throw new InvalidDataException("Invalid evidence count.");
        var remaining = new Dictionary<string,HarnessIndependentEvidence>();
        var sources = new HashSet<string>();
        foreach (var row in rows)
            if (row == null || string.IsNullOrWhiteSpace(row.Id) || string.IsNullOrWhiteSpace(row.Source) ||
                !sources.Add(row.Source) || !remaining.TryAdd(row.Id,row))
                throw new InvalidDataException("Missing or repeated evidence identity.");
        var frozen = new List<HarnessProject>();
        var probes = new Dictionary<string,HarnessBehavior[]>();
        var suites = new List<HarnessBehavior[]>();
        foreach (var input in tasks)
        {
            ct.ThrowIfCancellationRequested();
            var p = JsonSerializer.Deserialize<HarnessProject>(JsonSerializer.SerializeToUtf8Bytes(input))!;
            if (!remaining.Remove(p.Id,out var entry) || entry.Requirement != p.Requirement ||
                p.Tests.Length != 0 || (p.Files.Count != 1 && !(structuralReview && p.Files.Count==2 && p.OpenVerifier==null)) || p.Examples.Length != 2 ||
                p.OpenVerifier is { Consensus: null } || entry.Cases is not { Length: >=12 and <=72 })
                throw new InvalidDataException("Unbound independent scoring task.");
            var cases = entry.Cases;
            for (int i = 0; i < cases.Length; i++)
            {
                var t = cases[i];
                if (t == null || !p.Files.ContainsKey(t.Module) || t.Relation != null ||
                    t.Via != null && (t.Via.Length!=1 || !p.Files.ContainsKey(t.Via[0]) || t.Via[0]==t.Module) ||
                    t.Input.ValueKind == JsonValueKind.Undefined || t.Expected.ValueKind == JsonValueKind.Undefined ||
                    t.Input.GetRawText().Length > 8192 || t.Expected.GetRawText().Length > 8192 ||
                    cases.Take(i).Any(prev => prev.Module==t.Module && (prev.Via??[]).SequenceEqual(t.Via??[]) && JsonElement.DeepEquals(prev.Input,t.Input)) ||
                    i < 2 && (p.Examples[i].Module!=t.Module || t.Via!=null || !JsonElement.DeepEquals(p.Examples[i].Input,t.Input) ||
                        !JsonElement.DeepEquals(p.Examples[i].Expected,t.Expected) ||
                        p.Examples[i].Via != null || p.Examples[i].Relation != null))
                    throw new InvalidDataException("Invalid, overlapping or mismatched independent case.");
            }
            if (p.Files.Count==2 && (p.Files.Keys.Any(file=>
                cases[..8].Count(t=>t.Module==file && t.Via==null)<3 ||
                !cases[8..].Any(t=>t.Module==file && t.Via==null)) ||
                !cases[..8].Any(t=>t.Via!=null) || !cases[8..].Any(t=>t.Via!=null)))
                throw new InvalidDataException("Missing direct or composed coverage.");
            if (p.OpenVerifier != null && AuditConsensus(p,cases,ct).Contradicted != 0)
                throw new InvalidDataException("Consensus contradicted by independent evidence.");
            if (suites.Any(other => other.Length == cases.Length && cases.All(t => other.Any(o =>
                JsonElement.DeepEquals(t.Input,o.Input) && JsonElement.DeepEquals(t.Expected,o.Expected)))))
                throw new InvalidDataException("Repeated independent task under another identity.");
            suites.Add(cases);
            var shareable=cases[2..8];
            if (p.Files.Count==1 && structuralReview && HarnessStructuralReview.Scale(cases[..8]) is {} scaled &&
                !cases.Any(t=>JsonElement.DeepEquals(t.Input,scaled.Input)))
                shareable=[..shareable,scaled];
            if (p.Files.Count==1 && structuralReview && structuralRevision>=2 && shareable.Length==6 &&
                HarnessStructuralReview.PartialCell(p.Requirement,cases[0]) is {} partialCell &&
                !cases.Any(t=>JsonElement.DeepEquals(t.Input,partialCell.Input)))
                shareable=[..shareable,partialCell];
            probes.Add(p.Id,shareable);
            frozen.Add(p with { Tests = cases[8..] });
        }
        if (remaining.Count != 0) throw new InvalidDataException("Incomplete independent suite.");
        var catalog = new HarnessProjectCatalog(frozen,ct,probes);
        catalog.structuralReview=structuralReview;
        if (structuralReview) catalog.Digest=Hash("structural-v1/"+catalog.Digest+JsonSerializer.Serialize(catalog.checks));
        catalog.Digest = Hash("external-v1/" + approvedSha256 + catalog.Digest);
        return catalog;
    }

    /// <summary>Offline diagnostic only. No case or label is sent to the model. This aggregate
    /// cannot authorize promotion. Use WithIndependentScoring to bind the original evidence.</summary>
    public static HarnessAgreement AuditConsensus(HarnessProject task, IReadOnlyList<HarnessBehavior> observations,
        CancellationToken ct = default)
    {
        if (task.OpenVerifier is not { Consensus: { } current, Oracle: "" } verifier ||
            verifier.Program.RequestDigest != HarnessOpenVerifier.RequestHash(new(task.Id,task.Requirement,task.Examples)) ||
            observations.Count is <1 or >72 || task.Files.Count != 1 || verifier.PriorConsensus?.TieBreaker != null)
            throw new InvalidDataException("Invalid consensus audit.");
        current.Validate(verifier.Program);
        verifier.PriorConsensus?.Validate(verifier.Program);
        if (verifier.Tokens > 3000000 || verifier.Seconds > 420)
            throw new InvalidDataException("Verifier budget exceeded.");
        int matched = 0, contradicted = 0, abstained = 0;
        foreach (var t in observations)
        {
            ct.ThrowIfCancellationRequested();
            if (!task.Files.ContainsKey(t.Module) || t.Relation != null || t.Via != null ||
                t.Input.GetRawText().Length > 8192 || t.Expected.GetRawText().Length > 8192)
                throw new InvalidDataException("Invalid observation.");
            var a = current.TryInfer(t.Input,ct);
            var b = verifier.PriorConsensus?.TryInfer(t.Input,ct) ?? default;
            bool Wrong(JsonElement label) => label.ValueKind != JsonValueKind.Undefined &&
                !JsonElement.DeepEquals(label,t.Expected);
            if (Wrong(a) || Wrong(b)) contradicted++;
            else if (a.ValueKind == JsonValueKind.Undefined && b.ValueKind == JsonValueKind.Undefined) abstained++;
            else matched++;
        }
        return new(matched,contradicted,abstained);
    }

    public HarnessProjectCatalog WithVerifiedToolFlow(HarnessTaskEvaluation[] approved,HarnessProjectWitness[] witnesses)
    {
        var copy = WithToolHistory(approved);
        copy.Dependencies = HarnessToolDependencies.FromHistory(approved,witnesses);
        copy.Digest = Hash(copy.Digest + copy.Dependencies.Digest);
        return copy;
    }
}
