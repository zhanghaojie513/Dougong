using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace Dougong.Evolution;

/// <summary>One redacted lesson recorded from an optimization attempt, preventing repeated failed hypotheses.</summary>
public sealed record HarnessReflectionEntry(
    string Id,
    string ScopeKey,
    string CampaignId,
    string Hypothesis,
    string Stage,
    bool Succeeded,
    string FailureSummary,
    IReadOnlyList<string> AvoidConstraints,
    DateTimeOffset RecordedAtUtc);

/// <summary>
/// Durable, redacted cross-campaign reflection ledger keyed by optimization scope (e.g., cluster ID, bundle name,
/// or repository target). Persists failed hypotheses and negative constraints so subsequent rounds explore
/// distinct improvements rather than repeating falsified attempts.
/// </summary>
public sealed class HarnessReflectionLedger
{
    private const int MaxEntriesPerScope = 100;
    private readonly string _root;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    public HarnessReflectionLedger(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(_root);
    }

    public async Task RecordAsync(HarnessReflectionEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.ScopeKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.CampaignId);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.Hypothesis);

        var sanitized = new HarnessReflectionEntry(
            string.IsNullOrWhiteSpace(entry.Id) ? Guid.NewGuid().ToString("N") : entry.Id.Trim(),
            entry.ScopeKey.Trim(),
            entry.CampaignId.Trim(),
            TrimMax(HarnessEvidenceRedaction.Redact(entry.Hypothesis.Trim()), 512),
            TrimMax(string.IsNullOrWhiteSpace(entry.Stage) ? "Unknown" : entry.Stage.Trim(), 64),
            entry.Succeeded,
            TrimMax(HarnessEvidenceRedaction.Redact((entry.FailureSummary ?? "").Trim()), 1024),
            Array.AsReadOnly((entry.AvoidConstraints ?? [])
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => TrimMax(HarnessEvidenceRedaction.Redact(c.Trim()), 256))
                .Distinct(StringComparer.Ordinal)
                .Take(12)
                .ToArray()),
            entry.RecordedAtUtc == default ? DateTimeOffset.UtcNow : entry.RecordedAtUtc);

        var gate = _locks.GetOrAdd(sanitized.ScopeKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_root);
            var path = ScopePath(sanitized.ScopeKey);
            await using var fileLock = await HarnessFiles.Lock(LockPath(sanitized.ScopeKey), ct).ConfigureAwait(false);
            var existing = await ReadScopeAsync(path, ct).ConfigureAwait(false);
            existing.Add(sanitized);
            if (existing.Count > MaxEntriesPerScope)
                existing.RemoveRange(0, existing.Count - MaxEntriesPerScope);
            await HarnessFiles.Publish(path, existing, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<IReadOnlyList<HarnessReflectionEntry>> ListAsync(
        string scopeKey,
        int maxEntries = 12,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeKey);
        if (maxEntries is < 1 or > MaxEntriesPerScope)
            throw new ArgumentOutOfRangeException(nameof(maxEntries));

        var trimmedScope = scopeKey.Trim();
        var gate = _locks.GetOrAdd(trimmedScope, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_root);
            var path = ScopePath(trimmedScope);
            await using var fileLock = await HarnessFiles.Lock(LockPath(trimmedScope), ct).ConfigureAwait(false);
            var existing = await ReadScopeAsync(path, ct).ConfigureAwait(false);
            return Array.AsReadOnly(existing
                .OrderByDescending(e => e.RecordedAtUtc)
                .Take(maxEntries)
                .ToArray());
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<IReadOnlyList<string>> BuildReflectionLinesAsync(
        string scopeKey,
        int maxEntries = 8,
        int maxChars = 4000,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeKey);
        if (maxEntries is < 1 or > MaxEntriesPerScope) throw new ArgumentOutOfRangeException(nameof(maxEntries));
        if (maxChars < 256) throw new ArgumentOutOfRangeException(nameof(maxChars));

        var entries = await ListAsync(scopeKey, Math.Min(MaxEntriesPerScope, maxEntries * 2), ct).ConfigureAwait(false);
        var failed = entries.Where(e => !e.Succeeded).Take(maxEntries).ToArray();
        var lines = new List<string>();
        var used = 0;
        foreach (var item in failed)
        {
            var avoid = item.AvoidConstraints.Count > 0
                ? " Avoid: " + string.Join("; ", item.AvoidConstraints)
                : "";
            var line = $"[{item.Stage}] Falsified hypothesis: {item.Hypothesis} | Reason: {item.FailureSummary}{avoid}";
            if (used + line.Length + 1 > maxChars && lines.Count > 0)
                break;
            if (line.Length > maxChars)
                line = line[..maxChars];
            lines.Add(line);
            used += line.Length + 1;
        }
        return Array.AsReadOnly(lines.ToArray());
    }

    public async Task<string> BuildPromptConstraintsAsync(
        string scopeKey,
        int maxEntries = 8,
        int maxChars = 4000,
        CancellationToken ct = default)
    {
        var lines = await BuildReflectionLinesAsync(scopeKey, maxEntries, maxChars, ct).ConfigureAwait(false);
        if (lines.Count == 0) return "";
        var sb = new StringBuilder();
        sb.AppendLine("Prior falsified hypotheses (do NOT repeat these approaches):");
        foreach (var line in lines)
            sb.Append("- ").AppendLine(line);
        return sb.ToString().TrimEnd();
    }

    private string ScopePath(string scopeKey) =>
        Path.Combine(_root, HarnessFiles.Hash(Encoding.UTF8.GetBytes(scopeKey)).ToLowerInvariant() + ".json");

    private string LockPath(string scopeKey) => ScopePath(scopeKey) + ".lock";

    private static async Task<List<HarnessReflectionEntry>> ReadScopeAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path)) return [];
        try
        {
            var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            var parsed = JsonSerializer.Deserialize<List<HarnessReflectionEntry>>(bytes, HarnessBundleRules.Json);
            if (parsed is null)
                throw new JsonException("Reflection ledger JSON deserialized to null.");
            return parsed;
        }
        catch (JsonException ex)
        {
            var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff");
            var quarantinePath = $"{path}.corrupt-{stamp}";
            if (File.Exists(quarantinePath))
                quarantinePath = $"{quarantinePath}-{Guid.NewGuid().ToString("N")[..8]}";
            if (File.Exists(path))
                await HarnessFiles.MovePublishedAsync(path, quarantinePath, overwrite: false, CancellationToken.None).ConfigureAwait(false);
            throw new InvalidDataException(
                $"Reflection ledger file '{Path.GetFileName(path)}' is corrupted and was quarantined to '{Path.GetFileName(quarantinePath)}'.",
                ex);
        }
    }

    private static string TrimMax(string text, int max) => text.Length <= max ? text : text[..max];
}
