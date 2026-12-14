using System.Text.Json;
namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    private const string ExpandedCatalogHash = "04EF70826E743F7CC80A5F3E7FFFA1E180BAF77A7DA05388BE02B581462C90B6";
    private static void ValidateExpandedCatalog(JsonElement catalog, string hash)
    {
        var tasks = catalog.GetProperty("Tasks").EnumerateArray().ToArray();
        if (hash != ExpandedCatalogHash || catalog.GetProperty("Schema").GetString() != "historical-corpus-next.v1"
            || tasks.Length != 6 || tasks.Count(t => t.GetProperty("Split").GetString() == "development") != 4
            || tasks.Count(t => t.GetProperty("Split").GetString() == "validation") != 2
            || tasks.Select(t => t.GetProperty("After").GetString()).Distinct().Count() != 6
            || tasks.Select(t => t.GetProperty("TargetBefore").GetProperty("Path").GetString()).Distinct().Count() != 6
            || tasks.GroupBy(t => t.GetProperty("Family").GetString()).Any(g => g.Select(t => t.GetProperty("Split").GetString()).Distinct().Count() != 1))
            throw new InvalidDataException("Expanded catalog differs from the frozen six-task plan");
    }

    internal static async Task<int> CheckExpandedSelectionAsync(CancellationToken ct)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Dougong.slnx"))) root = root.Parent;
        var bytes = await File.ReadAllBytesAsync(Path.Combine(root!.FullName, "spike", "Dougong.Evolution.Experiment", "corpus-next", "catalog.json"), ct);
        using var catalog = JsonDocument.Parse(bytes);
        ValidateExpandedCatalog(catalog.RootElement, ByteHash(bytes));
        bool rejected = false;
        try { ValidateExpandedCatalog(catalog.RootElement, new string('0', 64)); } catch (InvalidDataException) { rejected = true; }
        if (!rejected) return 2;
        foreach (var split in new[] { "validation", "final-holdout" })
        {
            rejected = false;
            try { await RunCorpusAsync(true, 2, ct, split: split, expanded: true); } catch (InvalidDataException) { rejected = true; }
            if (!rejected) return 2;
        }
        rejected = false;
        try { await RunCorpusAsync(true, 1, ct, expanded: true); } catch (InvalidDataException) { rejected = true; }
        if (!rejected) return 2;
        rejected = false;
        try { await RunCorpusAsync(true, 2, ct, candidatePath: "not-read.json", expanded: true); } catch (InvalidDataException) { rejected = true; }
        if (!rejected) return 2;
        Console.WriteLine("EXPANDED SELECTION CHECK: 6/6; no provider calls");
        return 0;
    }
}
