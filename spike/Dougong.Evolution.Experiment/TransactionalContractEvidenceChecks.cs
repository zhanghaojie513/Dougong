using System.Text.Json;
namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    private static async Task<Check[]> CheckTransactionalEvidenceAsync(string dir, CancellationToken ct)
    {
        Directory.CreateDirectory(dir); var checks = new List<Check>();
        const string original = "public static class T { public static int X => 1; }\n";
        const string updated = "public static class T { public static int X => 2; }\n";
        foreach (var tool in new[] { "replace_text", "replace_lines", "apply_edits" })
        {
            var work = Path.Combine(dir, tool, "workspace"); Directory.CreateDirectory(work);
            await File.WriteAllTextAsync(Path.Combine(work, "T.cs"), original, ct);
            int compiles = 0; bool accept = false;
            var state = new RepairState(work) { TargetFile = "T.cs", TaskContract = "Preserve value. Preserve collection.", SyntaxGuard = true,
                TransactionalContractEvidence = true, AtomicEdits = true, CompileCandidate = (_, _) => { compiles++; return Task.FromResult(new ProcessResult(accept ? 0 : 1, "controlled compiler result")); } };
            EditContractClaim[] Evidence(string quote = "X => 2") => [new("O1", "covered", "Actual candidate location", quote), new("O2", "gap", "Unproven controlled clause", "")];
            JsonElement Args(EditContractClaim[] claims, string text = updated)
            {
                var data = tool switch
                {
                    "replace_text" => JsonSerializer.SerializeToElement(new { old_text = original, new_text = text, contract_evidence = claims.Select(c => new { id = c.Id, status = c.Status, reason = c.Reason, quote = c.Quote }) }),
                    "replace_lines" => JsonSerializer.SerializeToElement(new { source_hash = Program.Hash(original), start_line = 1, end_line = 1, new_text = text, contract_evidence = claims.Select(c => new { id = c.Id, status = c.Status, reason = c.Reason, quote = c.Quote }) }),
                    _ => JsonSerializer.SerializeToElement(new { source_hash = Program.Hash(original), edits = new[] { new { start_line = 1, end_line = 1, new_text = text } }, contract_evidence = claims.Select(c => new { id = c.Id, status = c.Status, reason = c.Reason, quote = c.Quote }) }),
                };
                return data;
            }
            async Task<JsonElement> Call(EditContractClaim[] claims, string text = updated)
            {
                var result = await new RepairTool(tool, state).ExecuteAsync(new(Guid.NewGuid().ToString("N"), tool, Args(claims, text)), ct);
                return result.Content;
            }
            var missing = await Call([Evidence()[0]]);
            var duplicate = await Call([Evidence()[0], Evidence()[0]]);
            var forged = await Call(Evidence("X => 1"));
            checks.Add(new(tool + "-contract-invalid-rejects-before-build", missing.GetProperty("error").GetString() == "contract-obligations-incomplete-or-duplicated"
                && duplicate.GetProperty("error").GetString() == "contract-obligations-incomplete-or-duplicated" && forged.GetProperty("error").GetString() == "unproven-contract-quote"
                && compiles == 0 && state.EditContract is null && File.ReadAllText(Path.Combine(work, "T.cs")) == original, "Missing/duplicate obligations and retained-source quotes cannot commit or consume builds/public checks"));
            var failed = await Call(Evidence());
            checks.Add(new(tool + "-failed-compile-never-publishes-contract-receipt", failed.GetProperty("error").GetString() == "candidate-build-error"
                && compiles == 1 && state.EditContract is null && File.ReadAllText(Path.Combine(work, "T.cs")) == original, "Grounded reflection of rejected candidate is not current-source evidence"));
            accept = true;
            var good = await Call(Evidence());
            checks.Add(new(tool + "-committed-contract-exact-source-and-negative-preserved", good.GetProperty("written").GetBoolean() && compiles == 2 && state.Verifications == 0
                && state.EditContract?.SourceHash == Program.Hash(updated) && state.EditContract.ContractHash == Program.Hash(state.TaskContract)
                && state.EditContract.Claims[1].Status == "gap" && File.ReadAllText(Path.Combine(work, "T.cs")) == updated,
                "No extra reviewer or public calls; actual candidate quotes bound after commit; gap never converted to covered"));
        }
        var preload = Path.Combine(dir, "preload"); Directory.CreateDirectory(preload);
        await File.WriteAllTextAsync(Path.Combine(preload, "Dependency.cs"), "public class Dependency {}\n", ct);
        await File.WriteAllTextAsync(Path.Combine(preload, "Driver.cs"), "HIDDEN_DRIVER_MUST_NOT_REACH_MODEL", ct);
        var statePreload = new RepairState(preload) { TargetFile = "T.cs", PreloadSource = true, TransactionalContractEvidence = true,
            TaskContract = "Preserve contract.", SupportFiles = ["Dependency.cs"] };
        var context = InitialHarnessContext(statePreload, original, "original task");
        checks.Add(new("preload-source-and-readable-dependencies-only", context.Contains(Program.Hash(original), StringComparison.Ordinal)
            && context.Contains("1: public static class T", StringComparison.Ordinal) && context.Contains("Dependency", StringComparison.Ordinal)
            && context.Contains("O1", StringComparison.Ordinal) && !context.Contains("HIDDEN_DRIVER", StringComparison.Ordinal), "No driver, test cases or fixed-source answer enters initial context"));
        checks.Add(new("preload-line-coordinates-match-edit-tools", !context.Contains("\n2: ", StringComparison.Ordinal), "No synthetic trailing EOF line in the one-line source/dependency snapshots"));
        checks.Add(new("legacy-initial-context-unchanged", InitialHarnessContext(new RepairState(preload), original, "original task") == "original task", "Original baseline prompt bytes retained"));
        var executing = new RepairTool("apply_edits", new RepairState(preload) { EarlyPublicFeedback = true });
        checks.Add(new("early-public-edit-declares-execution-permission", (executing.DescribePermission(JsonSerializer.SerializeToElement(new {})).Access & Dougong.Agent.ToolAccess.Execute) != 0,
            "Automatic public subprocesses are declared even when precommit compilation is disabled"));
        return checks.ToArray();
    }
}
