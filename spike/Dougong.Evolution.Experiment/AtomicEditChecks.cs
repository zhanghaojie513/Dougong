using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private static async Task<Check[]> CheckAtomicEditsAsync(string work, CancellationToken ct)
    {
        Directory.CreateDirectory(work);
        var path = Path.Combine(work, "Target.cs");
        var state = new RepairState(work) { TargetFile = "Target.cs", AtomicEdits = true };
        var dispatcher = new ToolDispatcher(new ExperimentApprover(), workspace: work);
        dispatcher.Register(new RepairTool("apply_edits", state));
        async Task<JsonElement> Call(object args)
        {
            var result = await dispatcher.DispatchAsync(new(Guid.NewGuid().ToString("N"), "apply_edits", JsonSerializer.SerializeToElement(args)), ct);
            return result.Result?.Content ?? JsonSerializer.SerializeToElement(new { error = "dispatcher-rejected" });
        }
        var checks = new List<Check>();
        const string original = "one\r\ntwo\r\nthree\r\nfour\r\nfive";
        await File.WriteAllTextAsync(path, original, ct);
        var edited = await Call(new { source_hash = Program.Hash(original), edits = new[]
        {
            new { start_line = 4, end_line = 5, new_text = "end" },
            new { start_line = 1, end_line = 1, new_text = "A\nB" },
            new { start_line = 3, end_line = 3, new_text = "" },
        } });
        const string expected = "A\r\nB\r\ntwo\r\nend";
        checks.Add(new("atomic-multiple-original-coordinates", edited.TryGetProperty("written", out _) && edited.GetProperty("editsApplied").GetInt32() == 3 && await File.ReadAllTextAsync(path, ct) == expected,
            "unordered insertion/replacement/deletion use one source version, preserving CRLF and missing final newline"));
        var stale = await Call(new { source_hash = Program.Hash(original), edits = new[] { new { start_line = 1, end_line = 1, new_text = "bad" } } });
        checks.Add(new("atomic-reject-stale-version", stale.GetProperty("error").GetString() == "stale-source-hash" && await File.ReadAllTextAsync(path, ct) == expected, "batch keeps optimistic version check"));
        var overlap = await Call(new { source_hash = Program.Hash(expected), edits = new[]
        {
            new { start_line = 1, end_line = 2, new_text = "bad" }, new { start_line = 2, end_line = 3, new_text = "bad" },
        } });
        checks.Add(new("atomic-overlap-no-partial-write", overlap.GetProperty("error").GetString() == "overlapping-edit-ranges" && await File.ReadAllTextAsync(path, ct) == expected, "overlapping ranges reject the whole transaction"));
        var outOfRange = await Call(new { source_hash = Program.Hash(expected), edits = new[]
        {
            new { start_line = 1, end_line = 1, new_text = "bad" }, new { start_line = 2, end_line = 99, new_text = "bad" },
        } });
        checks.Add(new("atomic-late-invalid-no-partial-write", outOfRange.GetProperty("error").GetString() == "line-out-of-range" && await File.ReadAllTextAsync(path, ct) == expected, "invalid later range never leaves earlier edits applied"));
        var hiddenPath = await Call(new { source_hash = Program.Hash(expected), edits = new[] { new { start_line = 1, end_line = 1, new_text = "bad", path = "Driver.cs" } } });
        var empty = await Call(new { source_hash = Program.Hash(expected), edits = Array.Empty<object>() });
        var tooMany = await Call(new { source_hash = Program.Hash(expected), edits = Enumerable.Range(1, 17).Select(_ => new { start_line = 1, end_line = 1, new_text = "bad" }).ToArray() });
        var badType = await Call(new { source_hash = Program.Hash(expected), edits = new[] { new { start_line = "1", end_line = 1, new_text = "bad" } } });
        checks.Add(new("atomic-enforces-schema-and-allowlist", new[] { hiddenPath, empty, tooMany, badType }.All(v => v.TryGetProperty("error", out _)) && await File.ReadAllTextAsync(path, ct) == expected,
            "no alternate path, empty/unbounded batch or coerced coordinates"));
        var oversized = await Call(new { source_hash = Program.Hash(expected), edits = new[] { new { start_line = 1, end_line = 1, new_text = new string('x', 64000) } } });
        checks.Add(new("atomic-final-size-no-write", oversized.GetProperty("error").GetString() == "source-too-large" && await File.ReadAllTextAsync(path, ct) == expected, "combined final source bound enforced before commit"));
        await File.WriteAllTextAsync(path, "a\nb\nc\n", ct);
        var adjacent = await Call(new { source_hash = Program.Hash("a\nb\nc\n"), edits = new[]
        {
            new { start_line = 1, end_line = 1, new_text = "first" }, new { start_line = 2, end_line = 3, new_text = "last" },
        } });
        checks.Add(new("atomic-adjacent-ranges-lf", adjacent.TryGetProperty("written", out _) && await File.ReadAllTextAsync(path, ct) == "first\nlast\n", "adjacent non-overlapping ranges and LF final newline preserved"));
        var beforeCancel = await File.ReadAllTextAsync(path, ct);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            await new RepairTool("apply_edits", state).ExecuteAsync(new("cancelled", "apply_edits", JsonSerializer.SerializeToElement(new
            {
                source_hash = Program.Hash(beforeCancel), edits = new[] { new { start_line = 1, end_line = 1, new_text = "bad" } },
            })), cancelled.Token);
        }
        catch (OperationCanceledException) { }
        checks.Add(new("atomic-cancel-cleans-temporary", await File.ReadAllTextAsync(path, ct) == beforeCancel && !Directory.EnumerateFiles(work, "*.tmp").Any(), "pre-cancelled edit leaves source and temporary directory unchanged"));
        return checks.ToArray();
    }
}
