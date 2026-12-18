using System.Text.Json;

namespace Dougong.Evolution;

public sealed record HarnessRecoveryDecision(string Stage, int? FirstDivergence, bool MayDeliver);

/// <summary>Compare direct and recovered host-approved paths. Never repeat a committed side effect.</summary>
public sealed class HarnessToolRecovery
{
    private readonly HarnessToolVerifier direct;
    private readonly HarnessToolVerifier recovered;
    public string Digest { get; }
    public IReadOnlyList<string> Direct => direct.Steps;
    public IReadOnlyList<string> Recovered => recovered.Steps;

    private HarnessToolRecovery(HarnessToolVerifier normal, HarnessToolVerifier retry)
    {
        direct = normal;
        recovered = retry;
        Digest = HarnessEditCatalog.Hash("recovery-v1/" + normal.Digest + retry.Digest);
    }

    public static HarnessToolRecovery? Learn(IEnumerable<HarnessTaskEvaluation> approved)
    {
        var rows = approved.Take(65).ToArray();
        if (rows.Length > 64 || rows.Any(r => r == null || r.Checks == null || r.Checks.Any(c => c == null)) || rows.Select(r => r.EvidenceId).Distinct().Count() != rows.Length) return null;
        var branches = new List<HarnessTaskEvaluation>[] { new(), new() };
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.ExecutionEvidence is not { ValueKind: JsonValueKind.Object } evidence ||
                !evidence.TryGetProperty("rejectedEdits", out var rejected) || rejected.ValueKind != JsonValueKind.Number ||
                !rejected.TryGetInt32(out var count) || count is < 0 or > 1 ||
                !evidence.TryGetProperty("trace", out var raw) || raw.ValueKind != JsonValueKind.Object ||
                !raw.TryGetProperty("outputHash", out var output) || output.ValueKind != JsonValueKind.String ||
                !hashes.Add(output.GetString()!)) return null;
            branches[count].Add(row);
        }
        var normal = HarnessToolVerifier.Learn(branches[0]);
        var retry = HarnessToolVerifier.Learn(branches[1]);
        if (normal == null || retry == null || normal.Steps.Distinct().Count() != normal.Steps.Count ||
            !retry.Steps.SequenceEqual(normal.Steps.Append(normal.Steps[^1]))) return null;
        foreach (var r in branches[1])
        {
            var trace = r.ExecutionEvidence!.Value.GetProperty("trace").Deserialize<HarnessRunTrace>(HarnessBundleRules.Json)!;
            if (!normal.Verify(trace, trace.OutputHash, 1)) return null;
        }
        return new(normal, retry);
    }

    /// <summary>Recover only an independently authorized final tool receipt after all non-delivery checks.
    /// Never rewrites the trace, original evaluation or persisted transcript. No side effect is retried.</summary>
    public string? RecoverReceipt(HarnessTaskEvaluation score, string authorizedReceipt)
    {
        if (!score.Completed || score.Passed || string.IsNullOrEmpty(authorizedReceipt) ||
            score.Checks == null || score.Checks.Any(c => c == null || c.EvidenceId != score.EvidenceId ||
                (!c.Passed && c.Name is not ("json" or "reference" or "recovery"))) ||
            score.Checks.Select(c => c.Name).Distinct().Count() != score.Checks.Count ||
            !score.Checks.Any(c => c.Name == "reference" && !c.Passed) ||
            !new[] { "source", "behavior", "tool-data", "tool-path", "boundary" }.All(name => score.Checks.Any(c => c.Name == name && c.Passed)) ||
            score.ExecutionEvidence is not { ValueKind: JsonValueKind.Object } e ||
            !e.TryGetProperty("rejectedEdits", out var rejected) || rejected.ValueKind != JsonValueKind.Number ||
            !rejected.TryGetInt32(out var discarded) || !e.TryGetProperty("trace", out var raw)) return null;
        HarnessRunTrace? trace;
        try { trace = raw.Deserialize<HarnessRunTrace>(HarnessBundleRules.Json); }
        catch (JsonException) { return null; }
        if (trace == null || trace.ProjectedTool != null || trace.OutputHash is not { Length: 64 } ||
            !trace.OutputHash.All(char.IsAsciiHexDigit)) return null;
        var decision = Diagnose(trace, discarded, HarnessEditCatalog.Hash(authorizedReceipt));
        return decision.Stage == "delivery" && decision.MayDeliver ? authorizedReceipt : null;
    }

    /// <summary>Indices are zero based. A failed text comparison can be repaired only from a separately
    /// authorized receipt. This method neither authorizes delivery nor performs any tool call.</summary>
    public HarnessRecoveryDecision Diagnose(HarnessRunTrace trace, int discarded, string? authorizedReceiptHash)
    {
        if (discarded is < 0 or > 1) return new("retry-budget", direct.Steps.Count - 1, false);
        var branch = discarded == 0 ? direct : recovered;
        if (trace.Calls == null) return new("missing-trace", 0, false);
        for (int i = 0; i < branch.Steps.Count; i++)
        {
            if (i >= trace.Calls.Count || trace.Calls[i]?.ToolId != branch.Steps[i] ||
                trace.Calls[i].Outcome != Dougong.Agent.ToolCallOutcome.Succeeded)
                return new("step", i, false);
        }
        if (trace.Calls.Count != branch.Steps.Count) return new("unexpected-repeat", branch.Steps.Count, false);
        if (authorizedReceiptHash == null || !branch.Verify(trace, authorizedReceiptHash) ||
            !direct.Verify(trace, authorizedReceiptHash, discarded)) return new("receipt", trace.Calls.Count - 1, false);
        if (trace.OutputHash != authorizedReceiptHash) return new("delivery", trace.Calls.Count, true);
        return new(discarded == 0 ? "direct" : "recovered", null, true);
    }
}
