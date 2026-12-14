using System.Text.Json;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;

namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    private static readonly JsonSerializerOptions CompactEvidenceJson = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    // Executed edits, model assertions and independent verdicts are distinct; none is a reference repair.
    private static JsonElement? ReadExecutionCounterexample(string dir, CorpusTask task, IReadOnlyList<HistoricalCheck> checks)
    {
        var submitted = Path.Combine(dir, "submission.json"); var sourcePath = Path.Combine(dir, "sealed-submission", task.Target);
        if (!File.Exists(submitted) || !File.Exists(sourcePath)) return null;
        using var document = JsonDocument.Parse(File.ReadAllText(submitted));
        var hash = ByteHash(File.ReadAllBytes(sourcePath));
        if (hash != document.RootElement.GetProperty("SourceHash").GetString()) throw new InvalidDataException("Executed-source provenance changed");
        EditContractReceipt? receipt = document.RootElement.TryGetProperty("EditContract", out var value) && value.ValueKind == JsonValueKind.Object ? value.Deserialize<EditContractReceipt>(Program.Json) : null;
        if (receipt is not null && (receipt.SourceHash != hash || receipt.ContractHash != Program.Hash(task.Definition.GetProperty("Contract").GetString()!)))
            throw new InvalidDataException("Execution counterexample provenance changed");
        var source = File.ReadAllText(sourcePath);
        if (receipt?.Claims.Any(c => c.Quote.Length > 0 && !source.Contains(c.Quote, StringComparison.Ordinal)) == true) throw new InvalidDataException("Recorded quote absent from sealed source");
        var originalLines = task.BeforeSource.Split('\n').Select(l => l.TrimEnd('\r')).ToHashSet(StringComparer.Ordinal);
        var changed = source.Split('\n').Select((line, i) => new { Line = i + 1, Text = line.TrimEnd('\r') })
            .Where(l => !string.IsNullOrWhiteSpace(l.Text) && !l.Text.TrimStart().StartsWith("//", StringComparison.Ordinal) && !originalLines.Contains(l.Text)).ToArray();
        var claims = receipt?.Claims ?? [];
        var compiler = checks.SelectMany(c => Regex.Matches(c.Actual, @"([A-Za-z0-9_.-]+\.cs)\((\d+),(\d+)\): error (CS\d+): ([^\r\n]+)"))
            .Select(m => new { File = m.Groups[1].Value, Line = m.Groups[2].Value, Column = m.Groups[3].Value, Code = m.Groups[4].Value, Message = m.Groups[5].Value.Split(" [", StringSplitOptions.None)[0] })
            .Distinct().Take(8).ToArray();
        for (int limit = 200; limit >= 12; limit /= 2)
        {
            var evidence = JsonSerializer.SerializeToElement(new
            {
                Kind = "contrastive-executed-edits-and-verdicts-v2", SubmittedSourceHash = hash, StartingSourceHash = Program.Hash(task.BeforeSource),
                ContractHash = Program.Hash(task.Definition.GetProperty("Contract").GetString()!), ObservedHostPassed = checks.Count > 0 && checks.All(c => c.Passed),
                ModelClaimsAreNotSemanticProof = true,
                SubmittedEditLines = changed.Take(24).Select(l => new { l.Line, TextExcerpt = l.Text[..Math.Min(l.Text.Length, limit)], Truncated = l.Text.Length > limit }),
                EditSelection = "Submitted lines absent from starting source; not a complete diff. Actual generated repair, not reference-fixed source.", OmittedEditLines = Math.Max(0, changed.Length - 24),
                SelfClaims = claims.Take(12).Select(c => new { c.Id, c.Status, ClaimExcerpt = c.Reason[..Math.Min(c.Reason.Length, limit)],
                    QuoteExcerpt = c.Quote[..Math.Min(c.Quote.Length, limit)], ClaimTruncated = c.Reason.Length > limit, QuoteTruncated = c.Quote.Length > limit }),
                ActualFailedChecks = checks.Where(c => !c.Passed).Take(8).Select(c => new { c.Name, Passed = false,
                    Origin = "Independent host check failed; not a refusal/success claim by the model.",
                    ActualExcerpt = c.Actual[..Math.Min(c.Actual.Length, limit)], Truncated = c.Actual.Length > limit }),
                CompilerErrors = compiler.Select(c => new { c.File, c.Line, c.Column, c.Code, MessageExcerpt = c.Message[..Math.Min(c.Message.Length, limit)], Truncated = c.Message.Length > limit }),
                OmittedClaims = Math.Max(0, claims.Count - 12), OmittedFailedChecks = Math.Max(0, checks.Count(c => !c.Passed) - 8),
            }, CompactEvidenceJson);
            if (evidence.GetRawText().Length <= 16384) return evidence;
        }
        throw new InvalidDataException("Execution excerpt exceeds bounded SDK evidence");
    }
    private static JsonElement? ReadPriorExecutionCounterexample(HarnessDevelopmentObservation observation, CorpusTask task)
    {
        var directory = Path.GetDirectoryName(observation.EvidenceId)!;
        using var host = JsonDocument.Parse(File.ReadAllText(observation.EvidenceId));
        var checks = host.RootElement.GetProperty("Checks").Deserialize<HistoricalCheck[]>(Program.Json)!;
        return ReadExecutionCounterexample(directory, task, checks);
    }
}
