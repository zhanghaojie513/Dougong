using System.Text.Json;

namespace Dougong.Evolution;

public sealed record HarnessProjectWitness(string EvidenceId, Dictionary<string,string> Files, HarnessBehavior[] Examples, string Receipt);
public sealed record HarnessFieldLink(string From, string To, bool Sha256);

/// <summary>Fit exact copies or SHA256 projections between named fields of different calls.
/// The host supplies a stable projection (e.g. call number plus JSON path) and trusted successes.</summary>
public sealed class HarnessToolDependencies
{
    public IReadOnlyList<HarnessFieldLink> Links { get; }
    public string Digest { get; }
    private HarnessToolDependencies(HarnessFieldLink[] links)
    {
        Links = Array.AsReadOnly(links);
        Digest = HarnessEditCatalog.Hash("links-v1/" + JsonSerializer.Serialize(links));
    }

    private static int Step(string key)
    {
        int dot = key.IndexOf('.');
        return dot is > 0 and <= 4 && dot < key.Length - 1 &&
            int.TryParse(key.AsSpan(0, dot), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out int step) ? step : -1;
    }

    /// <summary>Keys use a numeric step and field name separated by a dot, e.g. 1.id and 2.item.
    /// Require three distinct target values. Multiple consistent explanations cause abstention.</summary>
    public static HarnessToolDependencies? Learn(IEnumerable<IReadOnlyDictionary<string,string>> examples)
    {
        var rows = examples.Take(257).ToArray();
        if (rows.Length is < 3 or > 256 || rows.Any(r => r.Count is < 2 or > 32 ||
            r.Any(k => k.Key.Length > 128 || Step(k.Key) < 0 || k.Value is null || k.Value.Length > 16384))) return null;
        var links = new List<HarnessFieldLink>();
        var keys = rows[0].Keys.Order(StringComparer.Ordinal).ToArray();
        if (rows.Any(r => r.Count != keys.Length || keys.Any(k => !r.ContainsKey(k)))) return null;
        foreach (var target in keys)
        {
            if (rows.Select(r => r[target]).Distinct().Take(3).Count() < 3) continue;
            var matches = (from source in keys
                           where Step(source) < Step(target)
                           from hash in new[] {false,true}
                           where rows.All(r => (hash ? HarnessEditCatalog.Hash(r[source]) : r[source]) == r[target])
                           select new HarnessFieldLink(source, target, hash)).Take(2).ToArray();
            if (matches.Length == 1) links.Add(matches[0]);
        }
        return links.Count == 0 ? null : new(links.ToArray());
    }

    public bool Verify(IReadOnlyDictionary<string,string> fields) => Links.All(link =>
        fields.TryGetValue(link.From, out var source) && source is { Length: <= 16384 } &&
        fields.TryGetValue(link.To, out var target) && (link.Sha256 ? HarnessEditCatalog.Hash(source) : source) == target);

    internal static IEnumerable<Dictionary<string,string>> ProjectRows(JsonElement inspection, string receipt,
        IReadOnlyDictionary<string,string>? arguments)
    {
        var files = inspection.GetProperty("files").EnumerateObject().ToArray();
        var changes = JsonSerializer.Deserialize<JsonElement>(receipt).GetProperty("changes");
        if (changes.GetArrayLength() != files.Length || files.Length < (arguments == null ? 2 : 1) || files.Length > 8 ||
            files.Select(f => f.Name).Distinct().Count() != files.Length) throw new InvalidDataException("Invalid module pairing.");
        for (int i = 0; i < files.Length; i++)
        {
            var c = changes[i];
            yield return new()
            {
                ["01.file"] = files[i].Name, ["01.content"] = files[i].Value.GetString()!,
                ["02.file"] = c.GetProperty("file").GetString()!, ["02.before"] = c.GetProperty("before").GetString()!,
                ["02.source"] = arguments == null ? c.GetProperty("source").GetString()! : arguments[files[i].Name],
                ["03.source"] = c.GetProperty("source").GetString()!, ["03.after"] = c.GetProperty("after").GetString()!
            };
        }
    }

    internal static HarnessToolDependencies FromHistory(HarnessTaskEvaluation[] history, HarnessProjectWitness[] witnesses)
    {
        if (history.Length != witnesses.Length || witnesses.Select(w => w.EvidenceId).Distinct().Count() != history.Length)
            throw new InvalidDataException("Incomplete tool evidence.");
        var rows = new List<Dictionary<string,string>>();
        foreach (var w in witnesses)
        {
            var row = history.Single(r => r.EvidenceId == w.EvidenceId);
            var trace = row.ExecutionEvidence!.Value.GetProperty("trace").Deserialize<HarnessRunTrace>(HarnessBundleRules.Json)!;
            var read = JsonSerializer.SerializeToElement(new {files = w.Files, examples = w.Examples});
            if (trace.Calls[0].ContentHash != HarnessEditCatalog.Hash(read.GetRawText()) ||
                trace.Calls[^1].ContentHash != HarnessEditCatalog.Hash(w.Receipt))
                throw new InvalidDataException("Tool evidence differs from execution.");
            rows.AddRange(ProjectRows(read, w.Receipt, null));
        }
        var rule = Learn(rows);
        if (rule == null || !rule.Links.ToHashSet().SetEquals(new HarnessFieldLink[] {
            new("01.file","02.file",false), new("01.content","02.before",true),
            new("02.source","03.source",false), new("02.source","03.after",true) })) throw new InvalidDataException("Ambiguous project data flow.");
        return rule;
    }
}
