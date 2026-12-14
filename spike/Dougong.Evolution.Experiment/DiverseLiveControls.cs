using System.Text.Json;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private const string DiverseLiveCatalogHash = "2C07AD825A754F1B1F13A7BD7FF3B5FE4EDFF8B822E55C67B10F81D07D454072";
    private static void ValidateDiverseLiveCatalog(JsonElement catalog, string hash)
    {
        var tasks = catalog.GetProperty("Tasks").EnumerateArray().ToArray();
        var acquired = tasks.Where(t => t.GetProperty("Split").GetString() == "development").ToArray();
        var old = new[] { "workspace-gates", "resource-base", "manifest-snapshot", "terminal-margin" };
        var order = catalog.GetProperty("AcquisitionOrder").EnumerateArray().Select(t => t.GetString()!).ToArray();
        if (hash != DiverseLiveCatalogHash || catalog.GetProperty("Schema").GetString() != "historical-live-diversity.v1"
            || tasks.Length != 6 || acquired.Length != 4 || order.Length != 4 || order.Distinct().Count() != 4
            || acquired.Any(t => old.Contains(t.GetProperty("Id").GetString()))
            || !order.Order().SequenceEqual(acquired.Select(t => t.GetProperty("Id").GetString()!).Order())
            || acquired.Select(t => t.GetProperty("After").GetString()).Distinct().Count() != 4
            || acquired.Select(t => t.GetProperty("TargetBefore").GetProperty("Path").GetString()).Distinct().Count() != 4)
            throw new InvalidDataException("Diverse live catalog differs from the fixed four-scenario plan");
    }

    private static async Task CheckDiverseLiveControlsAsync(string directory, IReadOnlyDictionary<string, CorpusTask> tasks, CancellationToken ct)
    {
        var results = new List<object>();
        foreach (var task in tasks.Values.Where(t => t.Definition.GetProperty("Split").GetString() == "development"))
        {
            foreach (var fixedVersion in new[] { false, true })
            {
                var work = Path.Combine(directory, "controls", task.Id, fixedVersion ? "fixed" : "before");
                await PrepareCorpusAsync(work, task, fixedVersion ? task.FixedSource : task.BeforeSource, ct);
                foreach (var split in task.Definition.GetProperty("Cases").TryGetProperty("probe", out _) ? new[] { "public", "probe", "acceptance" } : new[] { "public", "acceptance" })
                {
                    var checks = await VerifyCorpusAsync(work, task, split, ct);
                    var expected = fixedVersion ? [] : task.Definition.GetProperty("ExpectedBeforeFailures").GetProperty(split)
                        .EnumerateArray().Select(v => v.GetString()!).ToArray();
                    var actual = checks.Where(c => !c.Passed).Select(c => c.Name).ToArray();
                    var valid = actual.SequenceEqual(expected);
                    results.Add(new { Task = task.Id, Fixed = fixedVersion, Split = split, Checks = checks, Valid = valid });
                    await SaveAsync(directory, "controls.json", results, ct);
                    if (!valid) throw new InvalidDataException("Historical control mismatch: " + task.Id + "/" + split + "/" + fixedVersion);
                }
            }
        }
        Console.WriteLine($"DIVERSE LIVE CONTROLS: {results.Count}/{results.Count} version/split groups matched; no provider calls");
    }
}
