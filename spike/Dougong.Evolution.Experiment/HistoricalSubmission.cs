using System.Globalization;
using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private const string SubmissionPolicyVersion = "explicit-submit.v1";
    private const string TerminalWorkflowVersion = "budget-reminder.submit.v1";
    private const string TerminalSystemSuffix = "Final handoff protocol: finish by calling submit_source with the current source_hash as the ONLY tool in that response. This freezes the exact file and ends model calls without a further prose response. Submission is not success: the host independently grades public and acceptance cases. Submit your best current attempt by request 12 even if checks still fail; do not claim unverified success. Text-only completion and budget exhaustion without a committed submit receipt are not submissions.";
    private const string TerminalWorkflowPolicy = """
        Host terminal-submission reminder (progress only; no extra task evidence):
        Request {0}/12, including this request; {1} further requests remain.
        Current source_hash: {2}. Edited from starting version: {3}. Public verification passed for current source: {4}. Verification calls used: {5}/2.
        Load the applicable skill once. Batch independent searches/reads and use one apply_edits for dependent edits. Aim to edit by request 5 and verify by request 8. Do not build or verify unchanged starting source; the host already established it fails. verify_examples already builds. Fix actual diagnostics; syntax validity or build success is not behavioral success.
        If public checks passed for current source, call submit_source now as your ONLY tool call. Otherwise reserve a request for submitting your best current attempt. With 0 further requests, call ONLY submit_source with the current hash now, even if incomplete; do not start another read/edit/verify cycle. With 1 further request, at most make one needed edit now and submit next. Do not finish with prose instead of the submit tool. Submission does not imply passing; the host scores the frozen source after stopping model calls.
        """;

    private static string RepairSystem(bool terminal) => terminal
        ? System.Replace("Finish by running verify_examples.", "Use verify_examples as feedback before submitting.", StringComparison.Ordinal) + "\n" + TerminalSystemSuffix
        : System;
    private static string RepairWorkflowHint(int call, bool edited, bool pass, int verifications, string hash, bool terminal) => terminal
        ? string.Format(CultureInfo.InvariantCulture, TerminalWorkflowPolicy, call, Math.Max(0, 12 - call), hash, edited, pass, verifications)
        : WorkflowHint(call, edited, pass, verifications);

    private sealed record SubmissionReceipt(string InvocationId, string SourceHash, string SnapshotPath, DateTimeOffset CreatedAt);
    private sealed record SubmissionDecision(bool Accepted, string Reason, string InvocationId, string SourceHash);

    private static async Task<string> ReadSubmittedSourceAsync(SubmissionReceipt receipt, CancellationToken ct)
    {
        var source = await File.ReadAllTextAsync(receipt.SnapshotPath, ct);
        if (Program.Hash(source) != receipt.SourceHash) throw new InvalidDataException("Submitted source hash mismatch");
        return source;
    }

    // ToolCallCompleted can be yielded even if its store commit failed. The receipt alone is insufficient.
    private static async Task<SubmissionDecision> CheckSubmissionCommitAsync(RepairState state, ToolDispatchResult result, IAgentStore store, CancellationToken ct)
    {
        var receipt = state.Submission!;
        SubmissionDecision Reject(string reason) => new(false, reason, receipt.InvocationId, receipt.SourceHash);
        if (result.InvocationId != receipt.InvocationId || result.ToolId != "submit_source" || result.Outcome != ToolCallOutcome.Succeeded)
            return Reject("submission-tool-not-successful");
        var declaredAlone = false;
        var started = false;
        var committed = false;
        long declaredAt = 0, startedAt = 0;
        bool HasHash(string? json, bool resultContent)
        {
            if (json is null) return false;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var content = doc.RootElement;
                return content.ValueKind == JsonValueKind.Object
                    && content.TryGetProperty(resultContent ? "sourceHash" : "source_hash", out var hash) && hash.ValueKind == JsonValueKind.String && hash.GetString() == receipt.SourceHash
                    && (!resultContent || content.TryGetProperty("submitted", out var submitted) && submitted.ValueKind == JsonValueKind.True);
            }
            catch (JsonException) { return false; }
        }
        await foreach (var record in store.ReadCommittedAsync(ct))
        {
            var p = record.Payload;
            if (p.ValueKind != JsonValueKind.Object) continue;
            if (record.Kind == StoreRecordKind.ModelResponse && p.TryGetProperty("calls", out var calls))
            {
                foreach (var call in calls.EnumerateArray())
                {
                    if (call.GetProperty("id").GetString() != receipt.InvocationId) continue;
                    declaredAt = record.Sequence;
                    declaredAlone = calls.GetArrayLength() == 1 && call.GetProperty("tool").GetString() == "submit_source"
                        && call.GetProperty("arguments").TryGetProperty("source_hash", out var hash) && hash.ValueKind == JsonValueKind.String && hash.GetString() == receipt.SourceHash;
                }
            }
            if (p.TryGetProperty("id", out var id) && id.GetString() == receipt.InvocationId && p.TryGetProperty("tool", out var tool) && tool.GetString() == "submit_source")
            {
                if (record.Kind == StoreRecordKind.ToolCallStarted && record.Sequence > declaredAt && declaredAt > 0
                    && p.TryGetProperty("arguments", out var args) && args.ValueKind == JsonValueKind.String && HasHash(args.GetString(), false))
                {
                    started = true;
                    startedAt = record.Sequence;
                }
                if (record.Kind == StoreRecordKind.ToolCallCompleted && started && record.Sequence > startedAt
                    && p.GetProperty("outcome").GetString() == nameof(ToolCallOutcome.Succeeded)
                    && p.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String && HasHash(content.GetString(), true)) committed = true;
            }
        }
        if (!declaredAlone) return Reject("submit-must-be-only-call");
        if (!started || !committed) return Reject("submission-completion-not-committed");
        try { _ = await ReadSubmittedSourceAsync(receipt, ct); }
        catch (InvalidDataException) { return Reject("submitted-snapshot-hash-mismatch"); }
        return new(true, "explicit-submission-committed", receipt.InvocationId, receipt.SourceHash);
    }

    private static async Task<SubmissionDecision?> ObserveRepairAsync(IAgentRuntime runtime, AgentRunRequest request, RepairState state,
        IAgentStore store, string log, List<AgentEvent> events, CancellationToken ct)
    {
        await foreach (var evt in runtime.RunAsync(request, ct))
        {
            events.Add(evt);
            await File.AppendAllTextAsync(Path.Combine(log, "events.jsonl"), JsonSerializer.Serialize(evt, evt.GetType()) + "\n", CancellationToken.None);
            if (state.TerminalSubmission && state.Submission is { } receipt && evt is AgentEvent.ToolCallCompleted completed
                && completed.Result.ToolId == "submit_source" && completed.Result.InvocationId == receipt.InvocationId)
            {
                var decision = await CheckSubmissionCommitAsync(state, completed.Result, store, ct);
                await SaveAsync(log, "host-submission-decision.json", decision, CancellationToken.None);
                // Dispose the SDK iterator before its next tool/model action. No SDK Completed event is fabricated.
                return decision;
            }
        }
        return null;
    }

    private static bool CanScoreRepair(bool terminal, bool loaded, string? failure, AgentRunOutcome? nativeOutcome, SubmissionDecision? decision) =>
        failure is null && loaded && (terminal ? decision?.Accepted == true : nativeOutcome == AgentRunOutcome.Completed);

    private sealed partial class RepairTool
    {
        private async Task<object> SubmitSourceAsync(JsonElement args, string invocationId, CancellationToken ct)
        {
            var source = await File.ReadAllTextAsync(Path.Combine(state.Work, state.TargetFile), ct);
            var hash = Program.Hash(source);
            if (state.ClosureActive && hash != state.ClosureSourceHash) return new { error = "closure-source-changed", submitted = false, sourceHash = hash };
            if (args.GetProperty("source_hash").GetString() != hash) return new { error = "stale-source-hash", sourceHash = hash, hint = "Submit the current source version." };
            if (state.StageChecks is not null)
            {
                if (state.CheckedEdit?.SourceHash != hash)
                    return new { error = "unchecked-source", submitted = false, sourceHash = hash };
                if (state.Verifications < 2 && state.LastPassHash != hash && !state.SubmissionPhase && !state.ClosureActive && state.CurrentRequest < state.SubmitAtRequest)
                    return new { error = "repair-public-failures", submitted = false, sourceHash = hash, checks = state.CheckedResults };
            }
            if (state.AdaptiveReview && !state.SourceValidationRequired && !state.SubmissionPhase && state.Verifications < 2
                && state.CurrentRequest + state.ContractReviewCalls < state.SubmitAtRequest && state.RepairClock?.Elapsed.TotalSeconds < state.SubmitAfterSeconds)
            {
                var feedback = await ValidateCurrentSourceAsync(state, "adaptive-submit", ct);
                if (state.SourceValidation?.SourceHash == hash && state.SourceValidation.PublicPassed
                    && (state.ContractReview is not { Completed: true, HasGaps: false } review || review.SourceHash != hash))
                    return new { error = "contract-review-needs-repair", sourceHash = hash, submitted = false, feedback };
            }
            if (state.SourceValidationRequired)
            {
                if (state.SourceValidation?.SourceHash != hash)
                    await ValidateCurrentSourceAsync(state, "submit_source", ct);
                if (state.SourceValidation?.SourceHash != hash)
                    return new { error = "current-source-validation-unavailable", sourceHash = hash, submitted = false };
                if (state.ContractAuditRequired && state.SourceValidation.PublicPassed)
                {
                    var review = await EnsureContractReviewAsync(state, ct);
                    if ((review is null || !review.Completed || review.HasGaps) && state.Verifications < 2 && !state.SubmissionPhase
                        && state.CurrentRequest + state.ContractReviewCalls < state.SubmitAtRequest && state.RepairClock?.Elapsed.TotalSeconds < state.SubmitAfterSeconds)
                        return new { error = "contract-review-needs-repair", sourceHash = hash, submitted = false, contractReview = review,
                            hint = "Address missing contract clauses while repair/verification budget remains; a public pass is not a complete contract proof." };
                }
                // A failed attempt remains scoreable, but cannot skip available repair/verification time.
                if (!state.SourceValidation.PublicPassed && state.Verifications < 2 && state.CurrentRequest < state.SubmitAtRequest
                    && !state.SubmissionPhase && state.RepairClock?.Elapsed.TotalSeconds < state.SubmitAfterSeconds)
                    return new { error = "current-source-public-failed", sourceHash = hash, submitted = false, checks = state.SourceValidation.Checks,
                        hint = "Use the remaining repair and verification budget before submitting. A failed final attempt will still be frozen and independently graded." };
            }
            var directory = state.SubmissionDirectory ?? throw new InvalidOperationException("Submission directory not configured");
            Directory.CreateDirectory(directory);
            var snapshot = Path.Combine(directory, "source.cs");
            await File.WriteAllTextAsync(snapshot, source, ct);
            var receipt = new SubmissionReceipt(invocationId, hash, snapshot, DateTimeOffset.UtcNow);
            await SaveAsync(directory, "receipt.json", receipt, ct);
            state.Submission = receipt;
            return new { submitted = true, sourceHash = hash, frozen = true, validation = state.SourceValidation, contractReview = state.ContractReview,
                failureHandoff = state.SourceValidation?.EvidenceOutcome == "ProgramTimedOut", note = "Submitted attempt; success is determined by independent host acceptance." };
        }
    }
}
