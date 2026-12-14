using System.Text;
using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution;

/// <summary>Host-owned, turn-bounded proof. The provider and independent task grader supply usage and checks;
/// the verifier checks committed tool causality and exact source bytes. Never construct this from model claims.</summary>
public sealed record HarnessSubmissionStoreProof(IAgentStore Store, long FirstSequence, long LastSequence,
    string SourceText, string FamilyId, HarnessSamplePartition Partition, HarnessExecutionCheckpoint Checkpoint,
    HarnessTaskEvaluation Evaluation, bool ProviderUsageVerified);

/// <summary>Concrete verifier for the existing submit_source contract. Read-only; no model calls or task reruns.</summary>
public sealed class SubmissionStoreSampleVerifier(
    Func<HarnessLiveObservation, CancellationToken, Task<HarnessSubmissionStoreProof?>> proofProvider) : IHarnessLiveSampleVerifier
{
    public async Task<HarnessLiveSample?> VerifyAsync(HarnessLiveObservation observation, CancellationToken ct)
    {
        var proof = await proofProvider(observation, ct);
        if (proof is null || !proof.ProviderUsageVerified || proof.Store.SessionId != observation.SessionId || proof.Store.Durability == StoreDurability.ProcessMemory
            || proof.FirstSequence < 1 || proof.LastSequence < proof.FirstSequence || proof.LastSequence - proof.FirstSequence >= 4096
            || proof.SourceText.Length > 1024 * 1024 || HarnessFiles.Hash(Encoding.UTF8.GetBytes(proof.SourceText)) != proof.Checkpoint.SourceHash
            || proof.Evaluation.Metrics?.Usage.Tokens is null || proof.Evaluation.Checks.Count == 0
            || proof.Evaluation.Passed != proof.Evaluation.Checks.All(c => c.Passed)) return null;
        try
        {
            var rows = new List<StoreRecord>(); long next = proof.FirstSequence; long size = 0;
            await foreach (var row in proof.Store.ReadCommittedAsync(ct))
            {
                if (row.Sequence < proof.FirstSequence) continue;
                if (row.Sequence > proof.LastSequence) break;
                if (row.Sequence != next++) return null;
                size += row.Payload.GetRawText().Length; if (size > 4 * 1024 * 1024) return null;
                rows.Add(row);
            }
            if (rows.Count == 0 || rows[^1].Sequence != proof.LastSequence || rows[0].Kind != StoreRecordKind.UserInput) return null;
            var declared = new Dictionary<string, (long Sequence, string Hash, bool Alone)>();
            var started = new Dictionary<string, long>(); var pending = new HashSet<string>();
            bool committed = false, anySubmission = false;
            foreach (var row in rows)
            {
                var payload = row.Payload; if (payload.ValueKind != JsonValueKind.Object) continue;
                if (row.Kind == StoreRecordKind.ModelResponse && payload.TryGetProperty("calls", out var calls) && calls.ValueKind == JsonValueKind.Array)
                {
                    foreach (var call in calls.EnumerateArray())
                    {
                        if (call.GetProperty("tool").GetString() != "submit_source") continue;
                        var id = call.GetProperty("id").GetString()!;
                        var hash = call.GetProperty("arguments").GetProperty("source_hash").GetString()!;
                        if (!declared.TryAdd(id, (row.Sequence, hash, calls.GetArrayLength() == 1))) return null;
                    }
                }
                if (row.Kind is not (StoreRecordKind.ToolCallStarted or StoreRecordKind.ToolCallCompleted)) continue;
                var invocation = payload.GetProperty("id").GetString()!;
                if (row.Kind == StoreRecordKind.ToolCallStarted)
                {
                    if (!pending.Add(invocation)) return null;
                    if (payload.GetProperty("tool").GetString() == "submit_source")
                    {
                        if (!declared.TryGetValue(invocation, out var declaration) || declaration.Sequence >= row.Sequence) return null;
                        using var args = JsonDocument.Parse(payload.GetProperty("arguments").GetString()!);
                        if (args.RootElement.GetProperty("source_hash").GetString() != declaration.Hash) return null;
                        started[invocation] = row.Sequence;
                    }
                    continue;
                }
                if (!pending.Remove(invocation) || payload.GetProperty("outcome").GetString() == "OutcomeUnknown") return null;
                if (payload.GetProperty("tool").GetString() != "submit_source" || payload.GetProperty("outcome").GetString() != "Succeeded") continue;
                using var content = JsonDocument.Parse(payload.GetProperty("content").GetString()!);
                if (!content.RootElement.TryGetProperty("submitted", out var submitted) || submitted.ValueKind != JsonValueKind.True) continue;
                anySubmission = true;
                if (declared.TryGetValue(invocation, out var d) && d.Alone && started.TryGetValue(invocation, out var at)
                    && at < row.Sequence && d.Hash == proof.Checkpoint.SourceHash
                    && content.RootElement.GetProperty("sourceHash").GetString() == d.Hash) committed = true;
            }
            if (pending.Count != 0 || proof.Checkpoint.Submitted != committed || !proof.Checkpoint.Submitted && anySubmission) return null;
            if (!proof.Checkpoint.Submitted && (observation.NativeOutcome != AgentRunOutcome.Completed || rows[^1].Kind != StoreRecordKind.RunFinished
                || rows[^1].Payload.GetProperty("outcome").GetString() != "Completed")) return null;
            var hashOfEvidence = HarnessFiles.Hash(JsonSerializer.SerializeToUtf8Bytes(new
            { proof.FirstSequence, proof.LastSequence, proof.Checkpoint.SourceHash, Records = rows }, HarnessBundleRules.Json));
            return new(observation.Id, proof.FamilyId, proof.Partition, proof.Checkpoint, proof.Evaluation, true, hashOfEvidence);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IOException)
        { return null; }
    }
}
