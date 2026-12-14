using System.Diagnostics;
using System.Text.Json;
using Dougong.Agent;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    private static async Task<Check[]> CheckSourceValidationAsync(string directory, CancellationToken ct)
    {
        var work = Path.Combine(directory, "workspace"); Directory.CreateDirectory(work);
        var sourcePath = Path.Combine(work, "Program.cs");
        const string original = "using System; Console.WriteLine(1);";
        await File.WriteAllTextAsync(sourcePath, original, ct);
        await File.WriteAllTextAsync(Path.Combine(work, "Directory.Build.props"), "<Project/>", ct);
        await File.WriteAllTextAsync(Path.Combine(work, "Fixture.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup></Project>", ct);
        var restore = await Execution.ProcessAsync(work, ["restore", "Fixture.csproj", "--ignore-failed-sources", "--nologo"], 60, ct);
        if (restore.ExitCode != 0) throw new IOException("Source-validation control restore failed");
        int actualRuns = 0;
        async Task<HistoricalCheck[]> Verify(CancellationToken token)
        {
            actualRuns++;
            var built = await Execution.ProcessAsync(work, ["build", "Fixture.csproj", "--no-restore", "--nologo", "-v", "quiet"], 60, token);
            if (built.ExitCode != 0) return [new("build", false, "compiles", built.Output)];
            var process = await Execution.ProcessAsync(work, ["bin/Debug/net11.0/Fixture.dll"], 20, token);
            return [new("public-result", process.ExitCode == 0 && process.Output.Trim() == "2", "2", process.Output.Trim())];
        }
        var state = new RepairState(work) { TargetFile = "Program.cs", ProjectFile = "Fixture.csproj", SourceValidationRequired = true,
            AtomicEdits = true, SyntaxGuard = true, TerminalSubmission = true, FinalRequestOnly = true, VerifyPublic = Verify,
            SubmissionDirectory = Path.Combine(directory, "handoff"), SubmitAtRequest = 11, SubmitAfterSeconds = 180,
            RepairClock = Stopwatch.StartNew(), CurrentRequest = 3 };
        async Task<JsonElement> Call(string name, object args) => (await SourceValidationGate(new RepairTool(name, state), state)
            .ExecuteAsync(new(Guid.NewGuid().ToString("N"), name, JsonSerializer.SerializeToElement(args)), ct)).Content;
        var checks = new List<Check>();
        var early = await Call("submit_source", new { source_hash = Program.Hash(original) });
        checks.Add(new("source-policy-early-submit-checks-and-returns-real-failure", early.GetProperty("error").GetString() == "current-source-public-failed"
            && actualRuns == 1 && state.Submission is null && state.SourceValidation is { Compiled: true, PublicPassed: false }, "real compiler and public process execute before a receipt can end repair"));
        var duplicate = await Call("verify_examples", new { });
        checks.Add(new("source-policy-same-version-reuses-real-evidence", duplicate.GetProperty("cached").GetBoolean() && actualRuns == 1 && state.Verifications == 1,
            "unchanged source does not consume the second public-run slot"));
        await Call("replace_text", new { old_text = "WriteLine(1)", new_text = "WriteLine(2)" });
        var edited = await File.ReadAllTextAsync(sourcePath, ct);
        checks.Add(new("source-policy-edit-invalidates-current-receipt", state.SourceValidation!.SourceHash != Program.Hash(edited), "a pass/check for old bytes cannot cover a new edit"));
        state.CurrentRequest = 8;
        ChatOptions Options()
        {
            var options = new ChatOptions();
            options.Attach(new[] { "read_file", "replace_text", "verify_examples", "submit_source" }.Select(n => SourceValidationGate(new RepairTool(n, state), state).Descriptor).ToArray());
            ConfigureFinalRequest(state, state.CurrentRequest, options); return options;
        }
        var forced = Options();
        var blocked = await Call("replace_text", new { old_text = "WriteLine(2)", new_text = "WriteLine(3)" });
        checks.Add(new("source-policy-forces-verification-declaration-and-execution", forced.ReadToolDeclarations().Single().Id == "verify_examples"
            && forced.MaxOutputTokens == 256 && blocked.GetProperty("error").GetString() == "current-source-verification-required"
            && await File.ReadAllTextAsync(sourcePath, ct) == edited, "unverified late edits cannot bypass the execution guard"));
        await Call("verify_examples", new { });
        var mixedRead = await Call("read_file", new { path = "Program.cs" });
        checks.Add(new("source-policy-phase-cannot-be-bypassed-by-mixed-tool-batch", mixedRead.GetProperty("error").GetString() == "current-source-verification-required",
            "phase is fixed per model request, including after its verification tool ran"));
        checks.Add(new("source-policy-repaired-version-has-real-passing-receipt", actualRuns == 2 && state.Verifications == 2
            && state.SourceValidation is { Compiled: true, PublicPassed: true } && state.SourceValidation.SourceHash == Program.Hash(edited), "both actual public processes share the two-run pool"));
        state.CurrentRequest = 9; _ = Options();
        var locked = await Call("replace_text", new { old_text = "WriteLine(2)", new_text = "WriteLine(3)" });
        checks.Add(new("source-policy-locks-edits-after-verification-budget", locked.GetProperty("error").GetString() == "checked-source-locked"
            && await File.ReadAllTextAsync(sourcePath, ct) == edited, "retains the last checked version instead of submitting new unchecked bytes"));
        var submit = await Call("submit_source", new { source_hash = Program.Hash(edited) });
        checks.Add(new("source-policy-submission-binds-exact-checked-bytes", submit.GetProperty("submitted").GetBoolean() && actualRuns == 2
            && await ReadSubmittedSourceAsync(state.Submission!, ct) == edited, "submission reuses a real current receipt without extra checks"));
        await File.WriteAllTextAsync(sourcePath, original, ct);
        var stale = new RepairState(work) { TargetFile = "Program.cs", SourceValidationRequired = true, Verifications = 2,
            SourceValidation = state.SourceValidation, SubmissionDirectory = Path.Combine(directory, "stale-handoff") };
        var denied = (await new RepairTool("submit_source", stale).ExecuteAsync(new("stale", "submit_source", JsonSerializer.SerializeToElement(new { source_hash = Program.Hash(original) })), ct)).Content;
        checks.Add(new("source-policy-rejects-stale-receipt-with-exhausted-budget", denied.GetProperty("error").GetString() == "current-source-validation-unavailable"
            && stale.Submission is null && actualRuns == 2, "a stale pass cannot authorize an unchecked version or a third public run"));
        return checks.ToArray();
    }
}
