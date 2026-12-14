using System.Text.Json;
using Dougong.Agent;
using Dougong.Evolution;

namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    // ToolPolicy.Target selects an allowlisted host implementation. No model text is executed.
    private const string SourceValidationProfile = "tools-source-validation-v1";
    private const string ContractValidationProfile = "tools-source-validation-contract-v2";
    private const string CompactContractProfile = "tools-source-validation-contract-v3";
    private sealed record SourceValidationReceipt(string SourceHash, bool Compiled, bool PublicPassed,
        int Verification, int Request, string Origin, DateTimeOffset CreatedAt, IReadOnlyList<HistoricalCheck> Checks)
    {
        public string EvidenceOutcome { get; init; } = "Completed";
        public bool CheckCompleted { get; init; } = true;
    }
    private static bool UsesSourceValidation(HarnessBundle bundle)
    {
        var target = bundle.Assets.Single(a => a.Kind == HarnessAssetKind.ToolPolicy).Target;
        return target switch { "tools" or ReadFirstProfile or SurfaceProfile or TransactionProfile or DirectedProfile or ActionsProfile or GuardProfile or BoundaryProfile or AdaptiveProfile or ContextualProfile or ScopedProfile => false, SourceValidationProfile or ContractValidationProfile or CompactContractProfile => true, _ => throw new InvalidDataException("Unknown host tool execution profile") };
    }
    private static bool NeedsSourceValidation(RepairState state) => state.SourceValidationRequired && !state.SubmissionPhase
        && state.CurrentRequest >= 8 && state.CurrentRequest < state.SubmitAtRequest && state.Verifications < 2
        && state.SourceValidation?.SourceHash != Program.Hash(File.ReadAllText(Path.Combine(state.Work, state.TargetFile)));
    private static IAgentTool SourceValidationGate(IAgentTool tool, RepairState state) => state.SourceValidationRequired ? new SourceValidationTool(tool, state) : tool;
    private sealed class SourceValidationTool(IAgentTool inner, RepairState state) : IAgentTool
    {
        public ToolDescriptor Descriptor => inner.Descriptor with
        {
            Version = state.CompactContractReview ? "source-validation-contract-v3" : state.ContractAuditRequired ? "source-validation-contract-v2" : "source-validation-v1",
            Description = state.CompactContractReview ? CompactDescription(inner.Descriptor) : inner.Descriptor.Description.Replace("Does not run tests or claim success;", "Runs missing current-source public checks within the shared budget and never claims task success;", StringComparison.Ordinal) + " Host execution profile: current-source verification receipts are hash-bound. From request8 a changed unverified source forces verify_examples before other work. Identical-source checks reuse the actual prior result without another verification. After both public runs, edits are locked to retain the checked version. submit_source checks the current source within the SAME two-run pool if needed; failed early submission returns actual feedback while repair budget remains. Final failed attempts are still independently scored, never claimed successful."
                + (state.ContractAuditRequired ? " Public passes also invoke an independent, tool-free contract review of these exact bytes. Use actual gaps/uncertainties as feedback; the review is not behavioral proof. Review calls share the SAME total12 model-request budget, so final submission may start earlier. A documented program timeout can be handed off only as a failed attempt, never as a successful check." : "")
        };
        private static string CompactDescription(ToolDescriptor tool) => tool.Id switch
        {
            "verify_examples" => "Run fixed PUBLIC checks on current source, including build; max2 actual runs, unchanged hashes reuse evidence. A pass triggers independent behavioral-contract review. Review gaps/uncertainties are feedback, not acceptance. Repair+review share total12 model calls; submission phase advances accordingly. No hidden cases.",
            "submit_source" => "FINAL handoff of exact source_hash; MUST be the ONLY call. Missing current-source checks/review run within the SAME budgets. Early unresolved gaps return feedback. A recorded program timeout may freeze only a FAILED attempt. Ends model calls after durable receipt; independent host checks decide success.",
            "apply_edits" or "replace_lines" or "replace_text" => tool.Description + " Edits lock after both public verification slots are spent.",
            _ => tool.Description,
        };
        public ToolPermission DescribePermission(JsonElement args) => inner.DescribePermission(args);
        public ToolExecutionPlan DescribeExecution(JsonElement args) => inner.DescribeExecution(args);
        public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation call, CancellationToken ct)
        {
            var id = inner.Descriptor.Id;
            object? rejected = state.SourceValidationPhase && id != "verify_examples"
                ? new { error = "current-source-verification-required", sourceUnchanged = true } : null;
            if (state.Verifications >= 2 && id is "apply_edits" or "replace_lines" or "replace_text")
                rejected = new { error = "checked-source-locked", sourceUnchanged = true, hint = "Both public verification runs are spent; retain and submit the checked version." };
            return rejected is null ? inner.ExecuteAsync(call, ct) : ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(rejected)));
        }
    }
    private static async Task<object> ValidateCurrentSourceAsync(RepairState state, string origin, CancellationToken ct)
    {
        var hash = Program.Hash(await File.ReadAllTextAsync(Path.Combine(state.Work, state.TargetFile), ct));
        if (state.SourceValidation is { } old && old.SourceHash == hash)
            return new { SourceHash = hash, Checks = old.Checks, cached = true, receipt = old,
                contractReview = state.ContractAuditRequired && old.PublicPassed ? await EnsureContractReviewAsync(state, ct) : null };
        if (state.Verifications >= 2) return new { error = "verification-budget", sourceHash = hash };
        var ordinal = ++state.Verifications;
        var checks = state.VerifyPublic is null ? await VerifyAsync(state.Work, "public", ct) : await state.VerifyPublic(ct);
        var programTimedOut = checks.Any(c => c.Name == "execution" && c.Actual.Contains("process-timeout", StringComparison.Ordinal));
        if ((checks.Length == 0 || checks.Any(c => c.Name is "execution" or "output-contract" || c.Name == "build" && c.Actual.Contains("process-timeout", StringComparison.Ordinal)))
            && !(state.ContractAuditRequired && programTimedOut))
            throw new IOException("Current source verification incomplete");
        if (Program.Hash(await File.ReadAllTextAsync(Path.Combine(state.Work, state.TargetFile), ct)) != hash)
            return new { error = "validation-source-changed", sourceHash = hash };
        var receipt = new SourceValidationReceipt(hash, !checks.Any(c => c.Name == "build" && !c.Passed), checks.All(c => c.Passed),
            ordinal, state.CurrentRequest, origin, DateTimeOffset.UtcNow, Array.AsReadOnly(checks))
        { EvidenceOutcome = programTimedOut ? "ProgramTimedOut" : "Completed", CheckCompleted = !programTimedOut };
        await File.AppendAllTextAsync(Path.Combine(Directory.GetParent(state.Work)!.FullName, "source-validation.jsonl"), JsonSerializer.Serialize(receipt) + "\n", ct);
        state.SourceValidation = receipt;
        if (receipt.PublicPassed) state.LastPassHash = hash;
        return new { SourceHash = hash, Checks = checks, cached = false, receipt,
            contractReview = state.ContractAuditRequired && receipt.PublicPassed ? await EnsureContractReviewAsync(state, ct) : null };
    }
}
