using Dougong.Agent;
using System.Text.Json;

namespace Dougong.Evolution;

/// <summary>Compile a deterministic ordered tool protocol from host-approved completed executions.</summary>
public sealed class HarnessToolVerifier
{
    public IReadOnlyList<string> Steps { get; }
    public string Digest { get; }
    private HarnessToolVerifier(string[] steps)
    {
        Steps = Array.AsReadOnly(steps);
        Digest = HarnessEditCatalog.Hash("ordered-v1/" + JsonSerializer.Serialize(steps));
    }

    private static bool Valid(HarnessRunTrace trace) =>
        trace is { Outcome: AgentRunOutcome.Completed, Requests: > 0 and <= 12, Calls.Count: >= 2 and <= 12 } &&
        trace.Calls.All(c => c is { Outcome: ToolCallOutcome.Succeeded, ContentHash.Length: 64 } &&
            !string.IsNullOrWhiteSpace(c.InvocationId) && !string.IsNullOrWhiteSpace(c.ToolId) &&
            c.ContentHash.All(char.IsAsciiHexDigit)) &&
        trace.Calls.Select(c => c.InvocationId).Distinct(StringComparer.Ordinal).Count() == trace.Calls.Count;

    /// <summary>Learn a path and verify it on further independent successful traces. No widening on disagreement.</summary>
    public static HarnessToolVerifier? Learn(IEnumerable<HarnessTaskEvaluation> approved)
    {
        var records = approved.Take(33).ToArray();
        if (records.Length is < 3 or > 32 || records.Select(r => r.EvidenceId).Distinct().Count() != records.Length) return null;
        HarnessToolVerifier? rule = null;
        var outputs = new HashSet<string>();
        foreach (var row in records)
        {
            if (!row.Passed || !row.Completed || !Guid.TryParseExact(row.EvidenceId, "N", out _) ||
                row.Checks.Count == 0 || row.Checks.Any(c => !c.Passed || c.EvidenceId != row.EvidenceId) ||
                row.ExecutionEvidence is not { ValueKind: JsonValueKind.Object } e ||
                !e.TryGetProperty("trace", out var raw)) return null;
            HarnessRunTrace? trace;
            try { trace = raw.Deserialize<HarnessRunTrace>(HarnessBundleRules.Json); }
            catch (JsonException) { return null; }
            if (trace == null || !Valid(trace) || !outputs.Add(trace.OutputHash)) return null;
            rule ??= new(trace.Calls.Select(c => c.ToolId).ToArray());
            if (!rule.Verify(trace, trace.OutputHash)) return null;
        }
        return rule;
    }

    /// <summary>Only one host-confirmed discarded submission immediately before the final call is allowed.</summary>
    public bool Verify(HarnessRunTrace trace, string expectedReceipt, int discarded = 0)
    {
        if (!Valid(trace) || discarded is < 0 or > 1 || trace.Calls.Count != Steps.Count + discarded ||
            trace.Calls[^1].ContentHash != expectedReceipt) return false;
        if (discarded == 1 && (trace.Calls[^2].ToolId != Steps[^1] || trace.Calls[^2].ContentHash == expectedReceipt)) return false;
        return trace.Calls.Take(Steps.Count - 1).Select(c => c.ToolId).SequenceEqual(Steps.SkipLast(1))
            && trace.Calls[^1].ToolId == Steps[^1];
    }
}
