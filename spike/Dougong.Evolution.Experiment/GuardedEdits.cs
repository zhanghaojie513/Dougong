using Dougong.Evolution;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private const string TransactionProfile = "tools-transaction-v5";
    private const string DirectedProfile = "tools-directed-checks-v4";
    private const string ActionsProfile = "tools-guarded-actions-v3";
    private const string GuardProfile = "tools-guarded-boundaries-v2";

    private sealed partial class RepairTool
    {
        private async Task<object> GuardedEditAsync(string path, string hash, string updated, CancellationToken ct)
        {
            var previous = state.CheckedEdit;
            if (previous is not null && previous.SourceHash != hash)
                return new { error = "checked-source-drift", written = false, sourceHash = hash };
            if (state.Verifications >= 2 || hash == Program.Hash(updated))
                return new { error = state.Verifications >= 2 ? "verification-budget" : "unchanged", written = false, sourceHash = hash };
            state.Verifications++;
            var checks = await state.StageChecks!(updated, ct);
            var proposedHash = Program.Hash(updated);
            var evidence = new HarnessCheckSnapshot(proposedHash, checks.Select(c => new HarnessCheckResult(c.Name, c.Passed, proposedHash)));
            var lost = previous?.RegressionsIn(evidence) ?? [];
            var failures = checks.Where(c => !c.Passed).ToArray();
            var remaining = 2 - state.Verifications;
            if (lost.Count != 0 || checks.Any(c => c.Name is "execution" or "output-contract" or "build"))
                return new { error = "candidate-not-committed", written = false, sourceHash = hash, rejectedHash = proposedHash,
                    lost, failures, remaining, hint = "Working source is unchanged. Use its returned hash, never the rejected hash." };
            if (!await CommitSourceAsync(path, hash, updated, ct))
                return new { error = "stale-source-hash", written = false };
            state.CheckedEdit = evidence;
            state.CheckedResults = checks;
            state.LastPassHash = failures.Length == 0 ? proposedHash : null;
            return new { written = true, sourceHash = proposedHash, totalLines = LineStarts(updated).Length,
                passed = failures.Length == 0, failures, remaining,
                currentLines = state.Directed && remaining > 0 && failures.Length > 0
                    ? string.Join("\n",updated.Split('\n').Select((line,i)=>$"{i+1}: {line}")) : null,
                hint = failures.Length == 0 || remaining == 0 ? "Submit this exact source_hash now." : "Fix all failures together in one edit." };
        }
    }

    private static async Task<HistoricalCheck[]> StageBoundaryAsync(string dir, CorpusTask task, string source, CancellationToken ct)
    {
        var stage = Path.Combine(dir, "guard", Guid.NewGuid().ToString("N"));
        await PrepareCorpusAsync(stage, task, source, ct);
        var checks = await BoundaryFeedbackAsync(dir, stage, task, ct);
        if (await File.ReadAllTextAsync(Path.Combine(stage, task.Target), ct) != source)
            throw new InvalidDataException("Staged source changed during verification");
        return checks;
    }
}
