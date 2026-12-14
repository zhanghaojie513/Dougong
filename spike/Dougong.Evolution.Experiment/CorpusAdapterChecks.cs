using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private static async Task<Check[]> CheckCorpusBoundaryAsync(string work, CancellationToken ct)
    {
        Directory.CreateDirectory(work);
        var target = Path.Combine(work, "Target.cs");
        await File.WriteAllTextAsync(target, "before\n", ct);
        await File.WriteAllTextAsync(Path.Combine(work, "Support.cs"), "read-only dependency", ct);
        await File.WriteAllTextAsync(Path.Combine(work, "SkillDiscovery.cs"), "unrelated", ct);
        var calls = 0;
        var state = new RepairState(work)
        {
            TargetFile = "Target.cs", ProjectFile = "Fixture.csproj", SupportFiles = ["Support.cs"],
            VerifyPublic = _ =>
            {
                calls++;
                return Task.FromResult<HistoricalCheck[]>([new("public-probe", true, "ok", "ok")]);
            },
        };
        var dispatcher = new ToolDispatcher(new ExperimentApprover(), workspace: work);
        foreach (var name in new[] { "read_file", "search_source", "replace_text", "replace_lines", "verify_examples" }) dispatcher.Register(new RepairTool(name, state));
        async Task<JsonElement> Call(string tool, object args)
        {
            var result = await dispatcher.DispatchAsync(new(Guid.NewGuid().ToString("N"), tool, JsonSerializer.SerializeToElement(args)), ct);
            return result.Result?.Content ?? JsonSerializer.SerializeToElement(new { error = "dispatcher-rejected" });
        }
        var checks = new List<Check>();
        var readTarget = await Call("read_file", new { path = "Target.cs" });
        var readSupport = await Call("read_file", new { path = "Support.cs" });
        checks.Add(new("corpus-read-target-and-dependency", readTarget.GetProperty("content").GetString() == "1: before" && readSupport.GetProperty("content").GetString() == "1: read-only dependency", "only explicit task files are readable"));
        var denied = new List<JsonElement>();
        foreach (var path in new[] { "Driver.cs", "../Target.cs", target, "SkillDiscovery.cs", "catalog.json", "manifest.json" }) denied.Add(await Call("read_file", new { path }));
        checks.Add(new("corpus-deny-host-and-unrelated-paths", denied.All(v => v.TryGetProperty("error", out _)), "host driver, catalog, absolute/traversal paths and old default target denied"));
        var injection = await Call("replace_text", new { old_text = "dependency", new_text = "changed", path = "Support.cs" });
        var edit = await Call("replace_text", new { old_text = "before", new_text = "after" });
        checks.Add(new("corpus-edit-only-configured-target", injection.TryGetProperty("error", out _) && edit.GetProperty("written").GetBoolean()
            && await File.ReadAllTextAsync(target, ct) == "after\n"
            && await File.ReadAllTextAsync(Path.Combine(work, "Support.cs"), ct) == "read-only dependency"
            && await File.ReadAllTextAsync(Path.Combine(work, "SkillDiscovery.cs"), ct) == "unrelated", "edit has no path selector and cannot touch dependencies or previous task"));
        var search = await Call("search_source", new { query = "after" });
        checks.Add(new("corpus-search-configured-target", search.GetProperty("totalMatches").GetInt32() == 1 && search.GetProperty("sourceHash").GetString() == Program.Hash("after\n"), "search targets current task source"));
        var selector = await Call("verify_examples", new { cases = "acceptance" });
        checks.Add(new("corpus-deny-hidden-case-selector", selector.TryGetProperty("error", out _) && calls == 0 && state.Verifications == 0, "hidden selector cannot reach public callback"));
        await Call("verify_examples", new { });
        var passedHash = state.LastPassHash;
        var second = await Call("replace_lines", new { source_hash = Program.Hash("after\n"), start_line = 1, end_line = 1, new_text = "again" });
        checks.Add(new("corpus-public-pass-source-binding", calls == 1 && passedHash == Program.Hash("after\n") && second.GetProperty("written").GetBoolean()
            && state.LastPassHash != Program.Hash(await File.ReadAllTextAsync(target, ct)), "public callback binds pass to source version; later edits invalidate it"));
        return checks.ToArray();
    }
}
