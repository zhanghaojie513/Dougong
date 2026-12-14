using System.Text.Json;
using Dougong.Evolution;

namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    private static async Task<Check[]> CheckCompactEvidenceAsync(string dir, CancellationToken ct)
    {
        Directory.CreateDirectory(dir); var checks = new List<Check>();
        var bundle = new HarnessBundle("compact-control", [new(HarnessAssetKind.SystemPrompt, "method", "control"),
            new(HarnessAssetKind.ContextPolicy, "context", JsonSerializer.Serialize(new HarnessContextPolicy(128000, 8192))),
            new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy(HarnessRepairTools))),
            new(HarnessAssetKind.CompletionCheck, "completion", JsonSerializer.Serialize(new HarnessCompletionPolicy(["compiled", "task"])))]);
        HarnessDevelopmentObservation O(string task, string path, bool pass) => new(task, "contract " + task, "controlled", [new("task", pass, path)], path, pass, new(pass ? 1 : 0, 1, new(100, null, "PLAN")));
        var failure = O("d1", "control/f.json", false); var protection = O("d2", "control/s.json", true); var pastFailure = O("d2", "control/past-f.json", false);
        var request = new HarnessOptimizationRequest(bundle, [failure]) { ProtectedObservations = [protection],
            PreviousAttempts = [new(1, bundle, false, "controlled", [pastFailure, protection])] };
        var compact = CompactOptimizationContext(request, null, out var map);
        checks.Add(new("compact-evidence-deduplicates-identical-observation", compact.GetProperty("evidence").EnumerateObject().Count() == 3 && map.Count == 3,
            "Repeated success in current protection and old attempt is represented once"));
        var currentId = compact.GetProperty("currentOptimizationSources")[0].GetString()!; var protectedId = compact.GetProperty("currentPassedCheckProtections")[0].GetString()!;
        checks.Add(new("host-provenance-keeps-current-failure-and-prior-mixed-outcome-distinct", map[currentId] == failure.EvidenceId && map[protectedId] == protection.EvidenceId
            && !compact.GetProperty("evidence").GetProperty(currentId).GetProperty("passed").GetBoolean()
            && compact.GetProperty("evidence").GetProperty(protectedId).GetProperty("passed").GetBoolean(),
            "Current source attribution does not cite a prior failure of a currently protected task"));
        bool rejected = false;
        try { CompactOptimizationContext(request with { ProtectedObservations = [protection with { Prompt = "changed" }] }, [new("control", "control", new(false, false, false, 8192, 180), [protection], [pastFailure])], out _); }
        catch (InvalidDataException) { rejected = true; }
        checks.Add(new("compact-evidence-rejects-task-contract-drift", rejected, "Cannot deduplicate different task contracts under one ID"));
        const string before = "public static class T { public static int X => 1; }\n";
        const string after = "public static class T { public static int X => 2; }\n";
        var sealedDir = Path.Combine(dir, "sealed-submission"); Directory.CreateDirectory(sealedDir);
        await File.WriteAllTextAsync(Path.Combine(sealedDir, "T.cs"), after, ct);
        await SaveAsync(dir, "submission.json", new { SourceHash = Program.Hash(after), EditContract = (object?)null }, ct);
        var taskFixture = new CorpusTask(JsonSerializer.SerializeToElement(new { Contract = "Controlled metadata fixture; not quality evidence." }), "control", "T.cs", before,
            "FORBIDDEN_REFERENCE_SOURCE", new Dictionary<string, string>(), "FORBIDDEN_DRIVER", "", "", [], []);
        var trace = ReadExecutionCounterexample(dir, taskFixture, [new HistoricalCheck("controlled", true, "fixture", "fixture")])!.Value;
        checks.Add(new("positive-contrast-contains-executed-edit-without-reference", trace.GetProperty("observedHostPassed").GetBoolean() && trace.GetProperty("selfClaims").GetArrayLength() == 0
            && trace.GetProperty("submittedEditLines").GetArrayLength() > 0 && trace.GetRawText().Contains("X => 2", StringComparison.Ordinal)
            && !trace.GetRawText().Contains("FORBIDDEN", StringComparison.Ordinal), "Successful baseline code is actual executed output, never a fixed-source/driver answer"));
        await File.WriteAllTextAsync(Path.Combine(sealedDir, "T.cs"), before, ct); rejected = false;
        try { ReadExecutionCounterexample(dir, taskFixture, []); } catch (InvalidDataException) { rejected = true; }
        checks.Add(new("contrastive-source-hash-mismatch-rejected", rejected, "A changed sealed file cannot supply optimizer execution evidence"));
        return checks.ToArray();
    }
}
