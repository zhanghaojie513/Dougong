using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution;

/// <summary>One intake work item summarized for cross-session review. Original evidence stays in the private directory.</summary>
public sealed record HarnessAggregateItem(string Id, string SessionId, HarnessRoute Route, HarnessIntakeOutcome Outcome,
    string Signal, IReadOnlyList<long> EvidenceSequences);

/// <summary>A repeated signal across sessions. Cluster membership does not prove a shared root cause.</summary>
public sealed record HarnessIssueCluster(string Signal, HarnessRoute Route, int Sessions, int Items,
    IReadOnlyList<string> WorkItemIds, IReadOnlyList<string> SessionIds);

/// <summary>Cross-session intake summary. Interrupted claims remain listed and are not replayed.</summary>
public sealed record HarnessAggregateReport(int WorkItems, int Sessions, IReadOnlyList<HarnessIssueCluster> Clusters,
    IReadOnlyList<HarnessAggregateItem> Items);

/// <summary>Group persisted intake results by session and observed signal. Does not diagnose, plan or activate.</summary>
public sealed class AutoHarnessAggregator
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _root;

    public AutoHarnessAggregator(string intakeRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(intakeRoot);
        _root = Path.GetFullPath(intakeRoot);
    }

    public async Task<HarnessAggregateReport> AggregateAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(_root)) return new(0, 0, [], []);
        var items = new List<HarnessAggregateItem>();
        foreach (var directory in Directory.GetDirectories(_root).OrderBy(p => p, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var resultPath = Path.Combine(directory, "result.json");
            var evidencePath = Path.Combine(directory, "evidence.json");
            if (!File.Exists(resultPath) || !File.Exists(evidencePath)) continue;
            var result = JsonSerializer.Deserialize<HarnessWorkItem>(await File.ReadAllBytesAsync(resultPath, cancellationToken), Json)
                ?? throw new InvalidDataException("Invalid work item result.");
            var evidence = JsonSerializer.Deserialize<HarnessEvidence>(await File.ReadAllBytesAsync(evidencePath, cancellationToken), Json)
                ?? throw new InvalidDataException("Invalid work item evidence.");
            if (result.Directory != directory && Path.GetFullPath(result.Directory) != Path.GetFullPath(directory))
                throw new InvalidDataException("Work item directory mismatch.");
            var diagnosisPath = Path.Combine(directory, "diagnosis.json");
            var sequences = File.Exists(diagnosisPath)
                ? (JsonSerializer.Deserialize<HarnessDiagnosis>(await File.ReadAllBytesAsync(diagnosisPath, cancellationToken), Json)
                    ?? throw new InvalidDataException("Invalid diagnosis.")).EvidenceSequences
                : evidence.Records.Take(1).Select(r => r.Sequence).ToArray();
            items.Add(new(result.Id, evidence.SessionId, result.Route, result.Outcome, Signal(evidence, result),
                Array.AsReadOnly(sequences.ToArray())));
        }

        var clusters = items.GroupBy(i => (i.Route, i.Signal))
            .Select(g => new HarnessIssueCluster(g.Key.Signal, g.Key.Route,
                g.Select(i => i.SessionId).Distinct(StringComparer.Ordinal).Count(), g.Count(),
                g.Select(i => i.Id).ToArray(), g.Select(i => i.SessionId).Distinct(StringComparer.Ordinal).ToArray()))
            .Where(c => c.Sessions >= 2)
            .OrderByDescending(c => c.Sessions).ThenByDescending(c => c.Items).ThenBy(c => c.Signal, StringComparer.Ordinal)
            .ToArray();
        return new(items.Count, items.Select(i => i.SessionId).Distinct(StringComparer.Ordinal).Count(), clusters, items);
    }

    internal static string Signal(HarnessEvidence evidence, HarnessWorkItem result)
    {
        if (evidence.RequiresReconciliation) return "reconcile";
        if (!evidence.Complete) return "incomplete";
        var failed = evidence.Records.Where(r => r.Kind == StoreRecordKind.ToolCallCompleted)
            .Select(ToolName).Where(n => n is not null).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        if (failed.Length > 0) return "tool:" + string.Join(",", failed!);
        if (evidence.Feedback.Category is { } category) return "feedback:" + category;
        return "route:" + result.Route;
    }

    private static string? ToolName(StoreRecord record)
    {
        if (!record.Payload.TryGetProperty("outcome", out var outcome) || outcome.ValueKind != JsonValueKind.String) return "unknown";
        if (string.Equals(outcome.GetString(), nameof(ToolCallOutcome.Succeeded), StringComparison.Ordinal)) return null;
        return record.Payload.TryGetProperty("tool", out var tool) && tool.ValueKind == JsonValueKind.String
            ? tool.GetString() : "unknown";
    }
}
