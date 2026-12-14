using System.Text.Json;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private sealed partial class RepairTool
    {
        private sealed record LineEdit(int First, int Last, string Text);

        private async Task<object> ApplyAtomicEditsAsync(string path, JsonElement args, bool syntaxGuard, CancellationToken ct)
        {
            var source = await File.ReadAllTextAsync(path, ct);
            var hash = Program.Hash(source);
            if (args.GetProperty("source_hash").GetString() != hash)
                return new { error = "stale-source-hash", sourceHash = hash, hint = "Read current source; submit all independent ranges in ONE apply_edits call." };
            var starts = LineStarts(source);
            var edits = new List<LineEdit>();
            foreach (var item in args.GetProperty("edits").EnumerateArray())
            {
                if (!item.GetProperty("start_line").TryGetInt32(out var first) || !item.GetProperty("end_line").TryGetInt32(out var last)
                    || first < 1 || first > last || last > starts.Length)
                    return new { error = "line-out-of-range", totalLines = starts.Length };
                edits.Add(new(first, last, item.GetProperty("new_text").GetString()!));
            }
            var ordered = edits.OrderBy(e => e.First).ToArray();
            for (var i = 1; i < ordered.Length; i++)
                if (ordered[i].First <= ordered[i - 1].Last) return new { error = "overlapping-edit-ranges" };
            var newline = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : source.Contains('\r') ? "\r" : "\n";
            var updated = source;
            // Apply from the bottom; every offset belongs to the original snapshot.
            foreach (var edit in ordered.Reverse())
            {
                var end = edit.Last < starts.Length ? starts[edit.Last] : source.Length;
                var replacement = edit.Text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", newline);
                if (replacement.Length > 0 && !replacement.EndsWith('\n') && !replacement.EndsWith('\r')
                    && (end < source.Length || source.EndsWith('\n') || source.EndsWith('\r'))) replacement += newline;
                updated = updated[..starts[edit.First - 1]] + replacement + updated[end..];
            }
            if (updated.Length > 64000) return new { error = "source-too-large" };
            if (CheckCandidateSyntax(updated, hash, syntaxGuard, ct) is { } syntaxError) return syntaxError;
            if (ValidateEditContract(state, updated, args, out var contractReceipt) is { } contractError) return contractError;
            if (state.SurfaceEnabled && MissingSurface(updated, state.PublicSurface,ct) is { Length: > 0 } missing)
                return new { error="missing-public-surface", written=false, sourceHash=hash, missing,
                    hint="Original source remains intact. Reapply the entire change against it. No build or verification consumed." };
            if (await CheckCandidateCompilationAsync(updated, hash, ct) is { } compileError) return compileError;
            if (state.StageChecks is not null) return await GuardedEditAsync(path, hash, updated, ct);
            if (!await CommitSourceAsync(path, hash, updated, ct)) return new { error = "stale-source-hash", hint = "Source changed before commit; no edits were applied." };
            await RecordEditContractAsync(state, contractReceipt, ct);
            if (state.EarlyPublicFeedback) return new { written = true, sourceHash = Program.Hash(updated), totalLines = LineStarts(updated).Length, compilation = state.LastCandidateCompilation, contractEvidence = state.EditContract, publicFeedback = await EarlyFeedbackAsync(state, ct) };
            if (state.CompileCandidate is not null) return new { written = true, sourceHash = Program.Hash(updated), totalLines = LineStarts(updated).Length, editsApplied = edits.Count, compilation = state.LastCandidateCompilation, contractEvidence = state.EditContract };
            if (state.TransactionalContractEvidence) return new { written = true, sourceHash = Program.Hash(updated), contractEvidence = state.EditContract };
            return new { written = true, sourceHash = Program.Hash(updated), totalLines = LineStarts(updated).Length, editsApplied = edits.Count };
        }

        private static async Task<bool> CommitSourceAsync(string path, string hash, string updated, CancellationToken ct)
        {
            var temporary = Path.Combine(Path.GetDirectoryName(path)!, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                await File.WriteAllTextAsync(temporary, updated, ct);
                ct.ThrowIfCancellationRequested();
                // Tool dispatch serializes edits; also catch external changes before committing.
                if (Program.Hash(await File.ReadAllTextAsync(path, ct)) != hash)
                    return false;
                File.Move(temporary, path, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            return true;
        }
    }
}
