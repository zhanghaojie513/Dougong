using System.Text.Json;
using System.Text.RegularExpressions;
using Dougong.Agent;

namespace Dougong.Evolution;

/// <summary>Route issues from committed execution records. Signals are hypotheses, not proven root causes.</summary>
public sealed class EvidenceHarnessDiagnoser : IHarnessDiagnoser
{
    private static readonly Regex SourceFault = new(
        @"\b(?:CS\d{4}|SyntaxError|Traceback|undefined reference|ENOENT|compile error|build failed)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public Task<HarnessDiagnosis> DiagnoseAsync(HarnessEvidence evidence, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        cancellationToken.ThrowIfCancellationRequested();
        var cited = Cite(evidence);
        if (evidence.RequiresReconciliation)
            return Result(HarnessRoute.Reconcile, "Unknown or interrupted tool effects require reconciliation before any optimizer.", cited);
        if (!evidence.Complete)
            return Result(HarnessRoute.Investigate, "Incomplete execution evidence; collect missing records before optimization.", cited);

        var failedTools = evidence.Records.Where(FailedTool).ToArray();
        if (failedTools.Any(r => SourceFault.IsMatch(Text(r))))
            return Result(HarnessRoute.Sdk, "A committed tool result contains a source or build fault. This is a routing hint, not a proven SDK root cause.",
                failedTools.Select(r => r.Sequence).ToArray());
        if (failedTools.Length > 0)
            return Result(HarnessRoute.Application, "A committed tool call failed. Application policy may be involved; the failure does not prove the cause.",
                failedTools.Select(r => r.Sequence).ToArray());

        var route = evidence.Feedback.Category switch
        {
            FeedbackCategory.ServiceStability or FeedbackCategory.ResourceCost => HarnessRoute.Environment,
            FeedbackCategory.ProductInteraction => HarnessRoute.Preference,
            _ => HarnessRoute.Investigate,
        };
        var reason = route == HarnessRoute.Investigate
            ? "No committed tool or build fault was found. Host review is required before selecting an optimizer."
            : "Feedback category is a triage hint; host evidence is required before selecting an application or SDK optimizer.";
        return Result(route, reason, cited);
    }

    private static Task<HarnessDiagnosis> Result(HarnessRoute route, string reason, long[] sequences) =>
        Task.FromResult(new HarnessDiagnosis(route, reason, sequences));

    private static long[] Cite(HarnessEvidence evidence)
    {
        var match = evidence.Records.Where(r => r.Sequence == evidence.Feedback.RecordSequence).Select(r => r.Sequence).ToArray();
        if (match.Length > 0) return match;
        if (evidence.Records.Count > 0) return [evidence.Records[0].Sequence];
        throw new InvalidDataException("Diagnosis requires committed evidence sequences.");
    }

    private static bool FailedTool(StoreRecord record)
    {
        if (record.Kind != StoreRecordKind.ToolCallCompleted) return false;
        if (!record.Payload.TryGetProperty("outcome", out var outcome) || outcome.ValueKind != JsonValueKind.String) return true;
        return !string.Equals(outcome.GetString(), nameof(ToolCallOutcome.Succeeded), StringComparison.Ordinal);
    }

    private static string Text(StoreRecord record) => record.Payload.GetRawText();
}
