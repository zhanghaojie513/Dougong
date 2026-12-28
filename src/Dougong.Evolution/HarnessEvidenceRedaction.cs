using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dougong.Agent;

namespace Dougong.Evolution;

/// <summary>Redact secrets and personal identifiers before evidence is sent to a model.
/// The private intake store keeps the original snapshot. Redaction cannot prove a payload is safe.</summary>
public static class HarnessEvidenceRedaction
{
    private static readonly Regex[] Patterns =
    [
        new(@"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z ]*PRIVATE KEY-----", RegexOptions.CultureInvariant),
        new(@"\b(?:sk|rk|pk)-[A-Za-z0-9_\-]{8,}\b", RegexOptions.CultureInvariant),
        new(@"\b(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,})\b", RegexOptions.CultureInvariant),
        new(@"\b(?:xox[baprs]-[A-Za-z0-9\-]{10,}|hf_[A-Za-z0-9]{20,}|AIza[0-9A-Za-z_\-]{35}|tp-[A-Za-z0-9]{24,})\b", RegexOptions.CultureInvariant),
        new(@"\bAKIA[0-9A-Z]{16}\b", RegexOptions.CultureInvariant),
        new(@"(?i)\b(?:bearer\s+)[A-Za-z0-9._\-+/=]{8,}", RegexOptions.CultureInvariant),
        new(@"(?i)\b(?:api[_-]?key|access[_-]?token|secret|password|passwd|pwd)\b\s*[:=]\s*['""]?[^\s'""]+", RegexOptions.CultureInvariant),
        new(@"\b[A-Z0-9._%+\-]+@[A-Z0-9.\-]+\.[A-Z]{2,}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"(?i)\b(?:mongodb|postgres|mysql|redis|amqp)://[^\s]+", RegexOptions.CultureInvariant),
        new(@"(?i)\b(?:https?|ftp|wss?)://[^/\s:@]+:[^/\s@]+@[^\s'""]+", RegexOptions.CultureInvariant),
    ];

    public static string Redact(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var redacted = text;
        foreach (var pattern in Patterns) redacted = pattern.Replace(redacted, "[redacted]");
        return redacted;
    }

    public static JsonElement RedactJson(JsonElement payload)
    {
        var node = JsonNode.Parse(payload.GetRawText());
        return JsonSerializer.SerializeToElement(Redact(node));
    }

    public static HarnessEvidence Redact(HarnessEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        var feedback = evidence.Feedback with { Note = evidence.Feedback.Note is null ? null : Redact(evidence.Feedback.Note) };
        var records = evidence.Records.Select(r => r with { Payload = RedactJson(r.Payload).Clone() }).ToArray();
        return evidence with
        {
            Feedback = feedback,
            Records = Array.AsReadOnly(records),
            Problems = Array.AsReadOnly(evidence.Problems.Select(Redact).ToArray()),
        };
    }

    private static JsonNode? Redact(JsonNode? node) => node switch
    {
        JsonValue value when value.TryGetValue<string>(out var text) => JsonValue.Create(Redact(text)),
        JsonArray array => new JsonArray(array.Select(Redact).ToArray()),
        JsonObject obj => new JsonObject(obj.Select(p => KeyValuePair.Create(p.Key, Redact(p.Value)))),
        _ => node?.DeepClone(),
    };
}
