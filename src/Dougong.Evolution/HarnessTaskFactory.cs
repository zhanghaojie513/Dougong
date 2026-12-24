using System.Text.Json;
using System.Text.RegularExpressions;
using Dougong.Agent;

namespace Dougong.Evolution;

/// <summary>Turn a failed committed turn into a host-evaluable task. The host still supplies the environment and checks.</summary>
public static class HarnessTaskFactory
{
    public static HarnessEvaluationTask? FromEvidence(HarnessEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        if (!evidence.Complete || evidence.RequiresReconciliation) return null;
        var input = evidence.Records.FirstOrDefault(r => r.Kind == StoreRecordKind.UserInput);
        if (input is null) return null;
        var prompt = Prompt(input.Payload);
        if (string.IsNullOrWhiteSpace(prompt) || prompt.Length > 65536) return null;
        var id = "s" + Sanitize(evidence.SessionId) + "-r" + evidence.Feedback.RecordSequence;
        if (id.Length > 128) id = id[..128];
        return new(id, prompt);
    }

    public static IReadOnlyList<HarnessEvaluationTask> FromEvidenceItems(IEnumerable<HarnessEvidence> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Select(FromEvidence).Where(t => t is not null).Cast<HarnessEvaluationTask>()
            .GroupBy(t => t.Id, StringComparer.Ordinal).Select(g => g.First()).ToArray();
    }

    private static string Prompt(JsonElement payload) => payload.ValueKind switch
    {
        JsonValueKind.String => payload.GetString() ?? "",
        JsonValueKind.Object when payload.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String => text.GetString() ?? "",
        JsonValueKind.Object when payload.TryGetProperty("prompt", out var prompt) && prompt.ValueKind == JsonValueKind.String => prompt.GetString() ?? "",
        _ => payload.GetRawText(),
    };

    private static string Sanitize(string value)
    {
        var cleaned = Regex.Replace(value ?? "", "[^A-Za-z0-9_-]", "-");
        return string.IsNullOrWhiteSpace(cleaned) ? "session" : cleaned;
    }
}
