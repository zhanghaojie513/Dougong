using Dougong.Agent;
using Dougong.Evolution;
using System.Text.Json;

namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    private const string ReliableHandoffPolicy = "bounded-submit-continuation-v1";
    private static bool CanContinueHandoff(RepairState state, double remainingSeconds)
    {
        if (!state.ReliableHandoff || !state.TerminalSubmission || state.Submission is not null
            || state.ClosureAttempts >= 2 || state.CurrentRequest + state.ContractReviewCalls >= 12) return false;
        var hash = Program.Hash(File.ReadAllText(Path.Combine(state.Work, state.TargetFile)));
        var reserve = state.SourceValidationRequired && state.SourceValidation?.SourceHash != hash ? 90
            : state.ContractAuditRequired && state.SourceValidation?.PublicPassed == true && state.ContractReview?.SourceHash != hash ? 50 : 10;
        return remainingSeconds >= reserve;
    }
    private static async Task<SubmissionDecision?> ObserveWithHandoffAsync(IAgentRuntime runtime, AgentRunRequest request, RepairState state,
        IAgentStore store, string log, List<AgentEvent> events, CancellationToken ct)
    {
        var decision = await ObserveRepairAsync(runtime, request, state, store, log, events, ct);
        if (state.CaptureStoppedCheckpoints) await CaptureStoppedCheckpointAsync(state, decision, events, log);
        if (decision is not null || !state.ReliableHandoff || events.OfType<AgentEvent.RunFinished>().LastOrDefault()?.Outcome != AgentRunOutcome.Completed)
            return decision;
        var sourceHash = Program.Hash(await File.ReadAllTextAsync(Path.Combine(state.Work, state.TargetFile), ct));
        while (!ct.IsCancellationRequested && CanContinueHandoff(state, state.RepairSeconds - (state.RepairClock?.Elapsed.TotalSeconds ?? state.RepairSeconds)))
        {
            if (state.ExecutionExtension is not null)
            {
                var transport = Directory.GetFiles(log, "transport-*.json").Order(StringComparer.Ordinal).LastOrDefault();
                if (transport is null && File.Exists(Path.Combine(log, "archived-terminal.json"))) transport = Path.Combine(log, "archived-terminal.json");
                var truncated = false;
                if (transport is not null)
                {
                    using var recorded = JsonDocument.Parse(await File.ReadAllTextAsync(transport, ct));
                    truncated = recorded.RootElement.TryGetProperty("StopReason", out var stop) && stop.GetString() == "max_tokens";
                }
                var hash = Program.Hash(File.ReadAllText(Path.Combine(state.Work, state.TargetFile)));
                var reserve = state.SourceValidationRequired && state.SourceValidation?.SourceHash != hash ? 90
                    : state.ContractAuditRequired && state.SourceValidation?.PublicPassed == true && state.ContractReview?.SourceHash != hash ? 50 : 10;
                var checkpoint = new HarnessExecutionCheckpoint(true, truncated, state.Submission is not null, hash,
                    state.CurrentRequest + state.ContractReviewCalls, 12, state.ClosureAttempts,
                    (decimal)(state.RepairSeconds - state.RepairClock!.Elapsed.TotalSeconds), reserve);
                var extensionDecision = await state.ExecutionExtension.DecideAsync(checkpoint, ct);
                await SaveAsync(log, "extension-decision-" + state.ClosureAttempts + ".json", new { checkpoint, extensionDecision }, ct);
                if (!HarnessExecutionBoundary.AllowsContinuation(checkpoint) || !extensionDecision.ContinueSubmission) break;
                // Process launch and package verification also consume the original task deadline.
                if (!CanContinueHandoff(state, state.RepairSeconds - state.RepairClock.Elapsed.TotalSeconds)) break;
            }
            state.ClosureActive = true;
            state.ClosureSourceHash = sourceHash;
            ++state.ClosureAttempts;
            await SaveAsync(log, $"closure-{state.ClosureAttempts:D2}-start.json", new
            {
                Policy = ReliableHandoffPolicy, Attempt = state.ClosureAttempts, SourceHash = sourceHash,
                RepairCallsUsed = state.CurrentRequest, ReviewCallsUsed = state.ContractReviewCalls,
                ElapsedSeconds = state.RepairClock!.Elapsed.TotalSeconds, RemainingSeconds = state.RepairSeconds - state.RepairClock.Elapsed.TotalSeconds,
                MaximumTotalProviderCalls = 12, MaximumClosureAttempts = 2, OutputTokens = 256, NoSourceEdits = true
            }, ct);
            var closure = new AgentRunRequest(request.SessionId, request.TurnId + "-handoff-" + state.ClosureAttempts, [],
                "HOST SUBMISSION-ONLY CONTINUATION. The previous model response ended without a committed handoff. "
                + "Do not repair, edit, read files, explain or repeat previous text. Call ONLY submit_source with source_hash=\"" + sourceHash
                + "\" as the only tool call. This freezes the current attempt; independent host acceptance decides success. "
                + "This call shares the original time and total12 repair/review request budget.", 1);
            decision = await ObserveRepairAsync(runtime, closure, state, store, log, events, ct);
            var unchanged = Program.Hash(await File.ReadAllTextAsync(Path.Combine(state.Work, state.TargetFile), ct)) == sourceHash;
            await SaveAsync(log, $"closure-{state.ClosureAttempts:D2}-result.json", new { Decision = decision, SourceUnchanged = unchanged,
                RepairCallsUsed = state.CurrentRequest, ReviewCallsUsed = state.ContractReviewCalls, ElapsedSeconds = state.RepairClock!.Elapsed.TotalSeconds }, ct);
            if (!unchanged) throw new InvalidDataException("Source changed during submission-only continuation");
            if (decision is not null) return decision;
        }
        await SaveAsync(log, "closure-stop.json", new { Reason = "No committed handoff within remaining original budget", state.ClosureAttempts,
            RepairCallsUsed = state.CurrentRequest, ReviewCallsUsed = state.ContractReviewCalls, ElapsedSeconds = state.RepairClock?.Elapsed.TotalSeconds,
            ReceiptInvented = false }, CancellationToken.None);
        return null;
    }
}
