using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Dougong.Agent;

/// <summary>Caller-inspected evidence for a project decision, such as session:id@sequence or a document location.</summary>
public sealed record DecisionMemorySource(string Reference, string Excerpt, DateTimeOffset? VerifiedAt = null);

/// <summary>An immutable content and lifecycle revision. Approval applies to this exact content and source.</summary>
public sealed record ProjectDecisionMemory(
    string DecisionId, int Revision, string Workspace, string Title, string Decision, string Rationale,
    DecisionMemorySource Source, MemoryArtifactState State, DateTimeOffset CreatedAt,
    string? ApprovedBy, string ContentHash)
{
    /// <summary>Checks that all content, provenance and lifecycle fields match the stored digest.</summary>
    [JsonIgnore]
    public bool IsIntact => ContentHash == ComputeHash(this);

    internal static string ComputeHash(ProjectDecisionMemory memory) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(memory with { ContentHash = string.Empty }, StorageJson)));

    internal static JsonSerializerOptions StorageJson { get; } = new();

}

/// <summary>A bounded recall item. GetHistoryAsync retrieves the complete, exact revision and evidence.</summary>
public sealed record DecisionMemoryHit(string DecisionId, int Revision, string Title, string Text, string SourceReference);

/// <summary>Truncated indicates that the result or character budget omitted available material.</summary>
public sealed record DecisionMemoryRecall(IReadOnlyList<DecisionMemoryHit> Items, bool Truncated);

/// <summary>
/// Single-writer, append-only project decisions with optimistic concurrency and immutable revision history.
/// A pending candidate leaves the last enabled revision available until explicit approval or revocation.
/// </summary>
public sealed class ProjectDecisionMemoryStore : IAsyncDisposable
{
    private readonly RevisionJournal<ProjectDecisionMemory> _journal;
    private ProjectDecisionMemoryStore(RevisionJournal<ProjectDecisionMemory> journal) => _journal = journal;

    /// <summary>The journal path, for permission descriptions and diagnostics.</summary>
    public string FilePath => _journal.FilePath;

    /// <summary>Opens the journal, discarding an unterminated tail and rejecting corrupt committed records.</summary>
    public static async Task<ProjectDecisionMemoryStore> OpenAsync(string path, CancellationToken cancellationToken = default)
    {
        var journal = await RevisionJournal<ProjectDecisionMemory>.OpenAsync(path, (item, history) =>
        {
            ValidateContent(item.Title, item.Decision, item.Rationale, item.Source);
            var previous = history.LastOrDefault(m => m.DecisionId == item.DecisionId);
            if (!item.IsIntact || !Enum.IsDefined(item.State) || item.Revision != (previous?.Revision ?? 0) + 1
                || previous is not null && !SameWorkspace(previous.Workspace, item.Workspace))
                throw new InvalidDataException("Invalid project decision revision or digest.");
        }, cancellationToken).ConfigureAwait(false);
        return new ProjectDecisionMemoryStore(journal);
    }

    /// <summary>
    /// Saves a new content revision. expectedRevision is zero for creation, otherwise the latest history revision.
    /// Without approvedBy the revision is a candidate. A nonblank approvedBy represents explicit host approval.
    /// </summary>
    public async Task<ProjectDecisionMemory> SaveAsync(
        string workspace, string decisionId, int expectedRevision, string title, string decision, string rationale,
        DecisionMemorySource source, string? approvedBy = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspace);
        ArgumentException.ThrowIfNullOrWhiteSpace(decisionId);
        if (decisionId.Length > 128 || decisionId.Any(char.IsControl))
            throw new ArgumentException("Invalid decision ID.", nameof(decisionId));
        ValidateContent(title, decision, rationale, source);
        var normalizedWorkspace = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace));
        return await _journal.AppendAsync(history =>
        {
            CheckVersion(history, normalizedWorkspace, decisionId, expectedRevision);
            var item = new ProjectDecisionMemory(decisionId, expectedRevision + 1, normalizedWorkspace,
                title.Trim(), decision.Trim(), rationale.Trim(), source,
                string.IsNullOrWhiteSpace(approvedBy) ? MemoryArtifactState.Candidate : MemoryArtifactState.Enabled,
                DateTimeOffset.UtcNow, string.IsNullOrWhiteSpace(approvedBy) ? null : approvedBy.Trim(), "");
            return item with { ContentHash = ProjectDecisionMemory.ComputeHash(item) };
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Approves the exact latest candidate, or revokes the decision including any pending candidate.</summary>
    public async Task<ProjectDecisionMemory> SetStateAsync(
        string workspace, string decisionId, int expectedRevision, MemoryArtifactState state,
        string actor, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        return await _journal.AppendAsync(history =>
        {
            var current = CheckVersion(history, workspace, decisionId, expectedRevision)
                ?? throw new KeyNotFoundException("Project decision not found.");
            if (state != MemoryArtifactState.Revoked
                && !(state == MemoryArtifactState.Enabled && current.State == MemoryArtifactState.Candidate))
                throw new InvalidOperationException("Only a candidate can be approved; a decision can be revoked.");
            var updated = current with
            {
                Revision = current.Revision + 1, State = state, ApprovedBy = actor.Trim(), CreatedAt = DateTimeOffset.UtcNow,
            };
            return updated with { ContentHash = ProjectDecisionMemory.ComputeHash(updated) };
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Lists the latest revision of each decision in this workspace, including candidates and revoked heads.</summary>
    public async Task<IReadOnlyList<ProjectDecisionMemory>> ListAsync(string workspace, CancellationToken cancellationToken = default)
    {
        var history = await SnapshotAsync(workspace, cancellationToken).ConfigureAwait(false);
        return history.GroupBy(m => m.DecisionId).Select(g => g.Last()).OrderByDescending(m => m.CreatedAt).ToArray();
    }

    /// <summary>Reads all exact revisions and their source excerpts, newest first, confined to one workspace.</summary>
    public async Task<IReadOnlyList<ProjectDecisionMemory>> GetHistoryAsync(
        string workspace, string decisionId, CancellationToken cancellationToken = default) =>
        (await SnapshotAsync(workspace, cancellationToken).ConfigureAwait(false))
            .Where(m => m.DecisionId == decisionId).Reverse().ToArray();

    /// <summary>Deterministic lexical recall over enabled heads with result and total character limits.</summary>
    public async Task<DecisionMemoryRecall> SearchAsync(
        string workspace, string query, int maxResults = 5, int maxChars = 6000, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Length > 2000 || maxResults is < 1 or > 20 || maxChars is < 256 or > 16000)
            throw new ArgumentOutOfRangeException(nameof(query), "Recall limits exceeded.");
        var terms = SearchTerms(query);
        var history = await SnapshotAsync(workspace, cancellationToken).ConfigureAwait(false);
        var matches = history.GroupBy(m => m.DecisionId)
            .Select(g => g.LastOrDefault(m => m.State is not (MemoryArtifactState.Candidate or MemoryArtifactState.Approved)))
            .Where(m => m is { State: MemoryArtifactState.Enabled })
            .Select(m => (Memory: m!, Score: terms.Count(t =>
                (m!.Title + "\n" + m.Decision + "\n" + m.Rationale).Contains(t, StringComparison.OrdinalIgnoreCase))))
            .Where(m => terms.Count == 0 || m.Score > 0)
            .OrderByDescending(m => m.Score).ThenByDescending(m => m.Memory.CreatedAt).ThenBy(m => m.Memory.DecisionId, StringComparer.Ordinal)
            .ToArray();
        var hits = new List<DecisionMemoryHit>();
        var remaining = maxChars;
        var truncated = false;
        foreach (var (memory, _) in matches)
        {
            var overhead = memory.DecisionId.Length + memory.Title.Length + memory.Source.Reference.Length + 32;
            if (hits.Count == maxResults || remaining <= overhead) { truncated = true; break; }
            var text = memory.Decision + "\n依据：" + memory.Rationale;
            var take = Math.Min(text.Length, remaining - overhead);
            // Preserve UTF-16 pairs at the output boundary.
            if (take > 0 && char.IsHighSurrogate(text[take - 1])) take--;
            hits.Add(new DecisionMemoryHit(memory.DecisionId, memory.Revision, memory.Title, text[..take], memory.Source.Reference));
            remaining -= take + overhead;
            truncated |= take < text.Length;
        }
        return new DecisionMemoryRecall(hits, truncated);
    }

    private async Task<ProjectDecisionMemory[]> SnapshotAsync(string workspace, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspace);
        return (await _journal.ReadAsync(ct).ConfigureAwait(false)).Where(m => SameWorkspace(m.Workspace, workspace)).ToArray();
    }

    private static ProjectDecisionMemory? CheckVersion(IReadOnlyList<ProjectDecisionMemory> history,
        string workspace, string id, int expectedRevision)
    {
        var current = history.LastOrDefault(m => m.DecisionId == id);
        if (expectedRevision < 0 || (current?.Revision ?? 0) != expectedRevision
            || current is not null && !SameWorkspace(current.Workspace, workspace))
            throw new InvalidOperationException("Project decision changed or belongs to another workspace. Refresh before saving.");
        return current;
    }

    private static void ValidateContent(string title, string decision, string rationale, DecisionMemorySource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (string.IsNullOrWhiteSpace(title) || title.Length > 200
            || string.IsNullOrWhiteSpace(decision) || decision.Length > 12000
            || string.IsNullOrWhiteSpace(rationale) || rationale.Length > 6000
            || string.IsNullOrWhiteSpace(source.Reference) || source.Reference.Length > 1000
            || string.IsNullOrWhiteSpace(source.Excerpt) || source.Excerpt.Length > 12000)
            throw new ArgumentException("Decision title, content, rationale and source evidence are required and must fit their limits.");
    }

    private static bool SameWorkspace(string a, string b) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static HashSet<string> SearchTerms(string query)
    {
        var terms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in Regex.Matches(query, @"[\p{L}\p{N}_]+"))
        {
            var word = match.Value;
            if (word[0] < '\u3400' || word.Length < 2) terms.Add(word);
            else for (var i = 0; i < word.Length - 1; i++) terms.Add(word.Substring(i, 2));
        }
        // Other scripts and symbols still support exact substring queries.
        if (terms.Count == 0 && !string.IsNullOrWhiteSpace(query)) terms.Add(query.Trim());
        return terms;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _journal.DisposeAsync();
}
