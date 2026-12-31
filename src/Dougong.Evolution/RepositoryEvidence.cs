using System.Collections.ObjectModel;
using System.Text.Json;

namespace Dougong.Evolution;

/// <summary>Canonical host observations for one input, including visible effects and exception type.
/// The host runs two independent reference implementations and replays the patch in reverse order.</summary>
public sealed record RepositoryWitness(string Input, bool Protected, string Original,
    string First, string Second, string Forward, string Reverse);

/// <summary>One applicable transformation. The trusted host binds the exact program, patch, base,
/// reference binaries and test contract. Family identifies common ancestry across repositories.</summary>
public sealed record RepositoryEvidence(string RuleHash, string Repository, string Family,
    string BaseCommit, string ContractHash, string PatchHash, string FirstEngine, string SecondEngine,
    RepositoryWitness[] Witnesses);

/// <summary>Immutable per-rule replay ledger. Supply the full applicable development history on
/// each advance, including failed attempts. No model vote or caller-provided pass bit is accepted.
/// Engine independence, complete coverage and provenance must be established by the host.</summary>
public sealed class RepositoryEvidenceLedger
{
    public string RuleHash { get; }
    public IReadOnlyDictionary<string,string> Receipts { get; }
    public bool Quarantined { get; }
    public bool Durable { get; }

    private static bool Hash(string? value) => value is {Length:64} && value.All(char.IsAsciiHexDigit);

    private RepositoryEvidenceLedger(string rule, Dictionary<string,string> receipts, bool failed, bool durable)
    {
        RuleHash = rule;
        Receipts = new ReadOnlyDictionary<string,string>(receipts);
        Quarantined = failed;
        Durable = durable;
    }

    public static RepositoryEvidenceLedger Replay(string rule, IEnumerable<RepositoryEvidence> history,
        RepositoryEvidenceLedger? previous = null)
    {
        if (!Hash(rule) || previous != null && previous.RuleHash != rule)
            throw new InvalidDataException("Changed or malformed rule.");
        var receipts = new Dictionary<string,string>(StringComparer.Ordinal);
        var families = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var failed = false;
        foreach (var row in history)
        {
            if (receipts.Count >= 512 || row == null || row.RuleHash != rule ||
                !Hash(row.ContractHash) || !Hash(row.PatchHash) ||
                row.Witnesses is not {Length:>=4 and <=512} ||
                new[]{row.Repository,row.Family,row.FirstEngine,row.SecondEngine}.Any(
                    s => string.IsNullOrWhiteSpace(s) || s.Length > 512 || s.Trim() != s) ||
                StringComparer.OrdinalIgnoreCase.Equals(row.FirstEngine,row.SecondEngine))
                throw new InvalidDataException("Incomplete replay evidence.");
            SdkPatchRules.Commit(row.BaseCommit);
            if (families.TryGetValue(row.Repository,out var prior) &&
                !StringComparer.OrdinalIgnoreCase.Equals(prior,row.Family))
                throw new InvalidDataException("Repository ancestry changed.");
            families[row.Repository] = row.Family;
            var inputs = new HashSet<string>(StringComparer.Ordinal);
            var coverage = 0;
            foreach (var w in row.Witnesses)
            {
                if (w == null || !inputs.Add(w.Input) ||
                    new[]{w.Input,w.Original,w.First,w.Second,w.Forward,w.Reverse}
                        .Any(s => string.IsNullOrEmpty(s) || s.Length > 8192))
                    throw new InvalidDataException("Incomplete or duplicate probe.");
                coverage |= 1 << ((w.Protected ? 2 : 0) + (w.Original == w.First ? 1 : 0));
                failed |= w.First != w.Second || w.First != w.Forward || w.First != w.Reverse;
            }
            failed |= coverage != 15;
            var key = JsonSerializer.Serialize(new[]{row.Repository,row.BaseCommit,row.ContractHash});
            if (!receipts.TryAdd(key,HarnessFiles.Hash(JsonSerializer.SerializeToUtf8Bytes(row))))
                throw new InvalidDataException("Duplicate replay scope.");
        }
        if (receipts.Count == 0 || previous != null && previous.Receipts.Any(
            p => !receipts.TryGetValue(p.Key,out var digest) || digest != p.Value))
            throw new InvalidDataException("Missing or changed historical receipt.");
        var independent = families.Values.Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Count() == 2;
        return new(rule,receipts,failed,!failed && independent);
    }
}
