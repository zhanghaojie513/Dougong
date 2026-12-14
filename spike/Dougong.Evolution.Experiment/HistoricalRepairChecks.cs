using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private static async Task<Check[]> CheckSourceEditingAsync(string work, CancellationToken ct)
    {
        var path = Path.Combine(work, "SkillDiscovery.cs");
        // Reproduce the actual failure: punctuation or a single Chinese character was retyped.
        const string original = "alpha\r\n// 不把它当 frontmatter：这样\"正文\"不会被误读。\r\nreturn (Defaults(), text);\r\nomega";
        await File.WriteAllTextAsync(path, original, ct);
        var state = new RepairState(work);
        var dispatcher = new ToolDispatcher(new ExperimentApprover(), workspace: work);
        foreach (var tool in new[] { "read_file", "search_source", "replace_text", "replace_lines" }) dispatcher.Register(new RepairTool(tool, state));
        async Task<JsonElement> Call(string tool, object args)
        {
            var result = await dispatcher.DispatchAsync(new(Guid.NewGuid().ToString("N"), tool, JsonSerializer.SerializeToElement(args)), ct);
            return result.Result?.Content ?? JsonSerializer.SerializeToElement(new { error = "dispatcher-rejected" });
        }
        var checks = new List<Check>();
        var search = await Call("search_source", new { query = "Defaults()" });
        checks.Add(new("literal-search-location", search.GetProperty("matches")[0].GetProperty("line").GetInt32() == 3 && search.GetProperty("sourceHash").GetString() == Program.Hash(original), "actual source line and version"));
        var read = await Call("read_file", new { path = "SkillDiscovery.cs", start_line = 2 });
        checks.Add(new("numbered-read", read.GetProperty("content").GetString()!.StartsWith("2: // 不把它当 frontmatter：这样\"正文\"不会被误读。\n3: return", StringComparison.Ordinal), "preserve punctuation with absolute line numbers"));
        var mismatch = await Call("replace_text", new { old_text = "// 不当它当 frontmatter：这样“正文”不会被误读。", new_text = "bad" });
        checks.Add(new("transcription-mismatch-no-write", mismatch.TryGetProperty("error", out _) && await File.ReadAllTextAsync(path, ct) == original, "no fuzzy edits"));
        var edit = await Call("replace_lines", new { source_hash = Program.Hash(original), start_line = 2, end_line = 3, new_text = "// corrected\nreturn safe;" });
        const string expected = "alpha\r\n// corrected\r\nreturn safe;\r\nomega";
        checks.Add(new("line-edit-recovers-mismatch", edit.TryGetProperty("written", out _) && await File.ReadAllTextAsync(path, ct) == expected && edit.GetProperty("sourceHash").GetString() == Program.Hash(expected), "replace read range; retain CRLF and untouched suffix"));
        var stale = await Call("replace_lines", new { source_hash = Program.Hash(original), start_line = 1, end_line = 1, new_text = "bad" });
        var range = await Call("replace_lines", new { source_hash = Program.Hash(expected), start_line = 4, end_line = 3, new_text = "bad" });
        var outside = await Call("replace_lines", new { source_hash = Program.Hash(expected), start_line = 1, end_line = 5, new_text = "bad" });
        var invalid = await Call("replace_lines", new { source_hash = Program.Hash(expected), start_line = "1", end_line = 1, new_text = "bad" });
        var denied = await Call("replace_lines", new { source_hash = Program.Hash(expected), start_line = 1, end_line = 1, new_text = "bad", path = "Driver.cs" });
        checks.Add(new("reject-stale-edit", stale.GetProperty("error").GetString() == "stale-source-hash", "old source version rejected"));
        checks.Add(new("reject-invalid-line-edits", new[] { range, outside, invalid, denied }.All(x => x.TryGetProperty("error", out _)) && await File.ReadAllTextAsync(path, ct) == expected, "reversed/outside/type/path failures do not write"));
        var emptySearch = await Call("search_source", new { query = "" });
        var multiline = await Call("search_source", new { query = "alpha\nomega" });
        var absent = await Call("search_source", new { query = "absent" });
        checks.Add(new("search-boundaries", emptySearch.TryGetProperty("error", out _) && multiline.TryGetProperty("error", out _) && absent.GetProperty("totalMatches").GetInt32() == 0, "literal single-line queries only"));
        var deletion = await Call("replace_lines", new { source_hash = Program.Hash(expected), start_line = 2, end_line = 3, new_text = "" });
        checks.Add(new("delete-lines", deletion.TryGetProperty("written", out _) && await File.ReadAllTextAsync(path, ct) == "alpha\r\nomega", "empty replacement deletes inclusive lines"));
        var current = await File.ReadAllTextAsync(path, ct);
        var eof = await Call("replace_lines", new { source_hash = Program.Hash(current), start_line = 2, end_line = 2, new_text = "end" });
        checks.Add(new("edit-eof-no-newline", eof.TryGetProperty("written", out _) && await File.ReadAllTextAsync(path, ct) == "alpha\r\nend", "last line and missing final newline retained"));
        await File.WriteAllTextAsync(path, "one\ntwo\n", ct);
        await Call("replace_lines", new { source_hash = Program.Hash("one\ntwo\n"), start_line = 2, end_line = 2, new_text = "final" });
        checks.Add(new("edit-eof-with-newline", await File.ReadAllTextAsync(path, ct) == "one\nfinal\n", "LF and final newline retained"));
        await File.WriteAllTextAsync(path, string.Join("\n", Enumerable.Repeat("match", 130)), ct);
        var capped = await Call("search_source", new { query = "match" });
        var page = await Call("read_file", new { path = "SkillDiscovery.cs", start_line = 121 });
        checks.Add(new("bounded-search-and-page", capped.GetProperty("matches").GetArrayLength() == 20 && capped.GetProperty("totalMatches").GetInt32() == 130 && capped.GetProperty("truncated").GetBoolean() && page.GetProperty("content").GetString()!.StartsWith("121: match", StringComparison.Ordinal) && page.GetProperty("content").GetString()!.Split('\n').Length == 10, "search cap and absolute pagination"));
        await File.WriteAllTextAsync(path, "alpha", ct);
        var oversized = await Call("replace_lines", new { source_hash = Program.Hash("alpha"), start_line = 1, end_line = 1, new_text = new string('x', 64001) });
        checks.Add(new("line-edit-size-bound", oversized.GetProperty("error").GetString() == "source-too-large" && await File.ReadAllTextAsync(path, ct) == "alpha", "oversized edit rejected without writing"));
        return checks.ToArray();
    }
}
