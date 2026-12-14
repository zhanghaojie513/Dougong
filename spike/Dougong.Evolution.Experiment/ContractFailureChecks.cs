using System.Diagnostics;
using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    private static Check[] CheckCompactContractPolicy(string domain, string composed)
    {
        var legacy = new RepairState("control") { SourceValidationRequired = true, ContractAuditRequired = true };
        var compact = new RepairState("control") { SourceValidationRequired = true, ContractAuditRequired = true, CompactContractReview = true };
        int Size(RepairState state) => HarnessRepairTools.Sum(id => SourceValidationGate(new RepairTool(id, state), state).Descriptor.Description.Length);
        var rows = new ContractReviewPayload([new("O1", "uncertain", "not proven", null!)], "control");
        var normalized = NormalizeNegativeEvidence(rows);
        ValidateContractCoverage(normalized, [new("O1", "behavior")], "source");
        bool positiveRejected = false;
        try { ValidateContractCoverage(NormalizeNegativeEvidence(new([new("O1", "covered", "unsupported", null!)], "control")), [new("O1", "behavior")], "source"); }
        catch (InvalidDataException) { positiveRejected = true; }
        return [
            new("compact-contract-uses-original-behavior-only", ContractObligations(domain).Length == 3 && ContractObligations(composed).Length > 3
                && !domain.Contains("read_file", StringComparison.Ordinal), "real catalog behavioral contract excludes appended host execution instructions"),
            new("compact-contract-normalizes-negative-only", normalized.Obligations[0].Evidence.Count == 0 && normalized.Obligations[0].Status == "uncertain" && positiveRejected,
                "missing negative evidence is empty, never an invented covered claim or source quote"),
            new("compact-contract-deduplicates-tool-context", Size(compact) < Size(legacy) * 0.7,
                $"descriptor character totals: compact={Size(compact)}, legacy={Size(legacy)}; actual model token use still measured in real trials"),
        ];
    }
    private static async Task<Check[]> CheckContractFailurePolicyAsync(string directory, CancellationToken ct)
    {
        var work = Path.Combine(directory, "workspace"); Directory.CreateDirectory(work);
        var path = Path.Combine(work, "Program.cs");
        await File.WriteAllTextAsync(Path.Combine(work, "Directory.Build.props"), "<Project/>", ct);
        await File.WriteAllTextAsync(Path.Combine(work, "Fixture.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup></Project>", ct);
        const string hanging = "using System.Threading; Thread.Sleep(Timeout.Infinite);";
        await File.WriteAllTextAsync(path, hanging, ct);
        var restored = await Execution.ProcessAsync(work, ["restore", "Fixture.csproj", "--ignore-failed-sources", "--nologo"], 60, ct);
        if (restored.ExitCode != 0) throw new IOException("Contract/failure control restore failed");
        int executions = 0;
        async Task<HistoricalCheck[]> ActualCheck(CancellationToken token)
        {
            executions++;
            var built = await Execution.ProcessAsync(work, ["build", "Fixture.csproj", "--no-restore", "--nologo", "-v", "quiet"], 60, token);
            if (built.ExitCode != 0) return [new("build", false, "compiles", built.Output)];
            var p = await Execution.ProcessAsync(work, ["bin/Debug/net11.0/Fixture.dll"], 1, token);
            return p.Output.Contains("process-timeout", StringComparison.Ordinal)
                ? [new("execution", false, "terminates", p.Output)] : [new("public-output", p.ExitCode == 0 && p.Output.Trim() is "1" or "2", "1 or 2", p.Output.Trim())];
        }
        var checks = new List<Check>();
        var failed = new RepairState(work) { TargetFile = "Program.cs", SourceValidationRequired = true, ContractAuditRequired = true,
            VerifyPublic = ActualCheck, CurrentRequest = 11, SubmitAtRequest = 11, SubmissionPhase = true,
            SubmissionDirectory = Path.Combine(directory, "failed-handoff") };
        var result = (await new RepairTool("submit_source", failed).ExecuteAsync(new("timeout", "submit_source", JsonSerializer.SerializeToElement(new { source_hash = Program.Hash(hanging) })), ct)).Content;
        checks.Add(new("failure-policy-real-program-timeout-has-negative-evidence", executions == 1 && failed.SourceValidation is { EvidenceOutcome: "ProgramTimedOut", CheckCompleted: false, PublicPassed: false },
            "actual compiled program timed out; no passing or complete-check receipt was invented"));
        checks.Add(new("failure-policy-timeout-can-complete-failed-handoff", result.GetProperty("submitted").GetBoolean() && result.GetProperty("failureHandoff").GetBoolean()
            && await ReadSubmittedSourceAsync(failed.Submission!, ct) == hanging, "exact failed bytes are frozen with explicit failure evidence"));
        await ValidateCurrentSourceAsync(failed, "verify_examples", ct);
        checks.Add(new("failure-policy-timeout-cache-does-not-repeat-hanging-program", executions == 1 && failed.Verifications == 1, "same-hash negative evidence can be reused without executing a hang again"));
        var old = new RepairState(work) { TargetFile = "Program.cs", SourceValidationRequired = true, VerifyPublic = ActualCheck };
        bool oldRejected = false;
        try { await ValidateCurrentSourceAsync(old, "verify_examples", ct); } catch (IOException) { oldRejected = true; }
        checks.Add(new("failure-policy-legacy-v1-semantics-retained", oldRejected && old.SourceValidation is null, "new negative-evidence disposition is opt-in, not a rewrite of old batches"));
        var missing = new RepairState(work) { TargetFile = "Program.cs", SourceValidationRequired = true, ContractAuditRequired = true,
            VerifyPublic = _ => throw new IOException("host unavailable") };
        bool unavailable = false;
        try { await ValidateCurrentSourceAsync(missing, "verify_examples", ct); } catch (IOException) { unavailable = true; }
        checks.Add(new("failure-policy-no-evidence-is-not-a-recorded-timeout", unavailable && missing.SourceValidation is null,
            "an arbitrary host failure cannot authorize a failed handoff as if a program actually ran"));

        const string contract = "Preserve input values. Preserve exposed values.";
        const string source = "using System; Console.WriteLine(1);";
        await File.WriteAllTextAsync(path, source, ct);
        var state = new RepairState(work) { TargetFile = "Program.cs", AtomicEdits = true, SyntaxGuard = true,
            SourceValidationRequired = true, ContractAuditRequired = true, TaskContract = contract, VerifyPublic = ActualCheck,
            CurrentRequest = 5, SubmitAtRequest = 11, SubmitAfterSeconds = 180, RepairClock = Stopwatch.StartNew(), SubmissionDirectory = Path.Combine(directory, "review-handoff") };
        // Explicit deterministic reviewer stub exercises host mechanics only; not counted as model/quality evidence.
        state.ReviewContract = (s, _) => Task.FromResult(new ContractReviewReceipt(Program.Hash(s), Program.Hash(contract), true, !s.Contains("WriteLine(2)", StringComparison.Ordinal),
            state.ContractReviewCalls, "control reviewer stub", [], "control-only"));
        await ValidateCurrentSourceAsync(state, "verify_examples", ct);
        var early = (await new RepairTool("submit_source", state).ExecuteAsync(new("early", "submit_source", JsonSerializer.SerializeToElement(new { source_hash = Program.Hash(source) })), ct)).Content;
        checks.Add(new("contract-policy-public-pass-does-not-skip-contract-gaps", early.GetProperty("error").GetString() == "contract-review-needs-repair"
            && state.Submission is null && state.ContractReviewCalls == 1, "public success returns independently reviewed obligations before ending repair"));
        await EnsureContractReviewAsync(state, ct);
        checks.Add(new("contract-policy-same-code-review-is-cached", state.ContractReviewCalls == 1, "no repeated reviewer call for identical code and contract"));
        await new RepairTool("replace_text", state).ExecuteAsync(new("edit", "replace_text", JsonSerializer.SerializeToElement(new { old_text = "WriteLine(1)", new_text = "WriteLine(2)" })), ct);
        await ValidateCurrentSourceAsync(state, "verify_examples", ct);
        checks.Add(new("contract-policy-new-version-needs-new-review", state.ContractReviewCalls == 2 && state.ContractReview is { Completed: true, HasGaps: false }
            && state.ContractReview.SourceHash == Program.Hash(await File.ReadAllTextAsync(path, ct)), "review evidence is invalidated by a source edit"));
        var atLimit = new RepairState(work) { TargetFile = "Program.cs", ContractAuditRequired = true, SourceValidation = state.SourceValidation,
            TaskContract = contract, CurrentRequest = 12, ReviewContract = (_, _) => throw new Exception("must not call") };
        checks.Add(new("contract-policy-review-shares-total-model-call-budget", await EnsureContractReviewAsync(atLimit, ct) is null && atLimit.ContractReviewCalls == 0,
            "review cannot add a thirteenth provider call"));

        var obligations = ContractObligations(contract);
        ContractCoverage Row(string id, string quote = "Console", int line = 1) => new(id, "covered", "source reference", [new(line, line, quote)]);
        foreach (var (name, payload) in new[]
        {
            ("omitted-clause", new ContractReviewPayload([Row("O1")], "control")),
            ("wrong-id", new ContractReviewPayload([Row("O1"), Row("invented")], "control")),
            ("invented-quote", new ContractReviewPayload([Row("O1", "not present"), Row("O2")], "control")),
            ("invalid-line", new ContractReviewPayload([Row("O1", line: 99), Row("O2")], "control")),
            ("unsupported-covered-claim", new ContractReviewPayload([new("O1", "covered", "unsupported", []), Row("O2")], "control")),
        })
        {
            bool rejected = false;
            try { ValidateContractCoverage(payload, obligations, source); } catch (InvalidDataException) { rejected = true; }
            checks.Add(new("contract-policy-rejects-" + name, rejected, "schema/source references cannot be invented or omitted"));
        }
        ValidateContractCoverage(new([Row("O1"), Row("O2")], "control"), obligations, source);
        checks.Add(new("contract-policy-valid-source-reference-is-not-behavioral-success", true, "a structurally valid review is feedback only; original independent host acceptance remains required"));
        return checks.ToArray();
    }
}
