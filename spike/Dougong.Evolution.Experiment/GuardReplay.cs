using System.Text.Json;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private static async Task ReplayGuardAsync(string repo, string dir, CancellationToken ct)
    {
        var catalog = Path.Combine(repo, "spike", "Dougong.Evolution.Experiment", "corpus-boundary");
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(catalog, "catalog.json"), ct));
        var task = await LoadCorpusTaskAsync(repo, catalog, doc.RootElement.GetProperty("Tasks")[0], ct);
        var history = Path.Combine(repo, "artifacts", "auto-harness-boundary", "batch-1", "trials",
            "84e83555bfcb4dfab07177c55235f711", "repair", "events.jsonl");
        var work = Path.Combine(dir, "replay");
        Directory.CreateDirectory(work);
        var path = Path.Combine(work, task.Target);
        await File.WriteAllTextAsync(path, task.BeforeSource, ct);
        var state = new RepairState(work) { TargetFile = task.Target, AtomicEdits = true, SyntaxGuard = true,
            TerminalSubmission = true, SubmissionDirectory = Path.Combine(dir,"handoff"),
            StageChecks = (source,t) => StageBoundaryAsync(dir, task, source,t) };
        async Task<JsonElement> Call(string tool, object args)
        {
            var result = await new RepairTool(tool,state).ExecuteAsync(new(Guid.NewGuid().ToString("N"),tool,JsonSerializer.SerializeToElement(args)),ct);
            return result.Content;
        }
        var responses = new List<JsonElement>();
        foreach (var line in File.ReadLines(history))
        {
            using var evt = JsonDocument.Parse(line);
            if (evt.RootElement.TryGetProperty("ToolId", out var tool) && tool.GetString() is "replace_lines" or "apply_edits")
                responses.Add(await Call(tool.GetString()!, evt.RootElement.GetProperty("Arguments")));
        }
        await SaveAsync(dir,"replay.json",responses,ct);
        const string kept = "CCC14B03E35C1F87B73600158C60638DB681171CDFD8459BF8DF896D3B7D2B82";
        const string lost = "7C0D5CEB1A430C94B912650C6536986F0EBA7FDBD50F9F1A2B08B6B81C14FFAD";
        if (responses.Count != 2 || responses[0].GetProperty("sourceHash").GetString()!=kept
            || responses[1].GetProperty("rejectedHash").GetString()!=lost
            || responses[1].GetProperty("lost")[0].GetString()!="zero-height"
            || Program.Hash(await File.ReadAllTextAsync(path,ct))!=kept) throw new InvalidDataException("Regression not blocked");
        var cached = await Call("verify_examples",new {});
        var exhausted = await Call("replace_text",new { old_text="reservedRows = 8",new_text="reservedRows = 0" });
        var stale = await Call("submit_source",new {source_hash=lost});
        var submitted = await Call("submit_source",new {source_hash=kept});
        await SaveAsync(dir,"calls.json",new {cached,exhausted,stale,submitted},ct);
        if (state.Verifications!=2 || !cached.GetProperty("cached").GetBoolean()
            || exhausted.GetProperty("error").GetString()!="verification-budget"
            || stale.GetProperty("error").GetString()!="stale-source-hash" || !submitted.GetProperty("submitted").GetBoolean()
            || Program.Hash(await File.ReadAllTextAsync(Path.Combine(dir,"handoff","source.cs"),ct))!=kept)
            throw new InvalidDataException("Receipt drift");
        Console.WriteLine("Replay: rejected zero-height regression, protected hash and budget verified");
    }
}
