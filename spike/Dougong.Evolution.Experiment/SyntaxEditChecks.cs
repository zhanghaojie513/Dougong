using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private static async Task<Check[]> CheckSyntaxEditsAsync(string work, CancellationToken ct)
    {
        Directory.CreateDirectory(work);
        var path = Path.Combine(work, "Target.cs");
        const string original = "class C\n{\n    int M() => 1;\n}\n";
        await File.WriteAllTextAsync(path, original, ct);
        var state = new RepairState(work) { TargetFile = "Target.cs", AtomicEdits = true, SyntaxGuard = true };
        var dispatcher = new ToolDispatcher(new ExperimentApprover(), workspace: work);
        foreach (var tool in new[] { "replace_text", "replace_lines", "apply_edits" }) dispatcher.Register(new RepairTool(tool, state));
        async Task<JsonElement> Call(string tool, object args)
        {
            var result = await dispatcher.DispatchAsync(new(Guid.NewGuid().ToString("N"), tool, JsonSerializer.SerializeToElement(args)), ct);
            return result.Result?.Content ?? JsonSerializer.SerializeToElement(new { error = "dispatcher-rejected" });
        }
        var checks = new List<Check>();
        var textError = await Call("replace_text", new { old_text = "M()", new_text = "M(" });
        var lineError = await Call("replace_lines", new { source_hash = Program.Hash(original), start_line = 4, end_line = 4, new_text = "" });
        var batchError = await Call("apply_edits", new { source_hash = Program.Hash(original), edits = new[]
        {
            new { start_line = 3, end_line = 3, new_text = "    int M() => 2;" },
            new { start_line = 4, end_line = 4, new_text = "" },
        } });
        checks.Add(new("syntax-errors-reject-all-edit-tools", new[] { textError, lineError, batchError }.All(r => r.GetProperty("error").GetString() == "syntax-error")
            && await File.ReadAllTextAsync(path, ct) == original, "text, line and multi-range syntax errors retain the entire original file"));
        checks.Add(new("syntax-diagnostics-use-candidate-coordinates", lineError.GetProperty("diagnostics")[0].GetProperty("code").GetString() == "CS1513"
            && lineError.GetProperty("diagnostics")[0].GetProperty("candidateLine").GetInt32() > 0
            && lineError.GetProperty("sourceHash").GetString() == Program.Hash(original), "missing brace returns parser diagnostic and retained hash"));
        checks.Add(new("syntax-rejection-keeps-verification-budget", state.Verifications == 0 && state.Builds == 0 && state.LastPassHash is null, "parse rejection consumes no build or public-verification slot and cannot count as a pass"));
        // Each change alone would break the class; the complete transaction is valid.
        var complete = await Call("apply_edits", new { source_hash = Program.Hash(original), edits = new[]
        {
            new { start_line = 1, end_line = 1, new_text = "class C {" },
            new { start_line = 2, end_line = 2, new_text = "" },
        } });
        const string combined = "class C {\n    int M() => 1;\n}\n";
        checks.Add(new("syntax-validates-complete-transaction", complete.TryGetProperty("written", out _) && await File.ReadAllTextAsync(path, ct) == combined, "related edits are parsed together rather than rejected one by one"));
        var semanticOnly = await Call("replace_text", new { old_text = "=> 1;", new_text = "=> UnknownSymbol;" });
        checks.Add(new("syntax-is-not-semantic-or-behavioral-success", semanticOnly.TryGetProperty("written", out _) && state.LastPassHash is null && state.Verifications == 0,
            "unresolved symbols are left for real compilation; parser cannot manufacture behavioral pass"));
        checks.Add(new("syntax-no-temporary-residue", !Directory.EnumerateFiles(work, "*.tmp").Any(), "rejected and committed edits leave no temporary source files"));
        return checks.ToArray();
    }
}
