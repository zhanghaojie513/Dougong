using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dougong.Agent;

[JsonConverter(typeof(JsonStringEnumConverter<HandoffCheckStatus>))]
public enum HandoffCheckStatus { Passed, Failed, NotRun, Unknown }
[JsonConverter(typeof(JsonStringEnumConverter<TaskHandoffState>))]
public enum TaskHandoffState { Draft, Committed }

/// <summary>Historical command outcome. A passed or failed claim must retain evidence, not imply a fresh execution.</summary>
public sealed record HandoffCheck(string Command, HandoffCheckStatus Status, DecisionMemorySource? Evidence = null);
public sealed record HandoffDecisionReference(string DecisionId, int Revision);

/// <summary>Task continuity content. Sources and outcomes remain historical evidence, not execution authority.</summary>
public sealed record TaskHandoffContent(string SourceSessionId, string Goal, IReadOnlyList<string> CompletionCriteria,
    string Progress, IReadOnlyList<HandoffCheck> Checks, IReadOnlyList<string> RemainingWork,
    IReadOnlyList<string> Blockers, string NextStep, IReadOnlyList<HandoffDecisionReference> Decisions,
    IReadOnlyList<DecisionMemorySource> Sources, IReadOnlyList<string> ReferencedFiles);

public sealed record HandoffFileState(string Path, bool Exists, string? ContentHash, string? Diagnostic = null);
public sealed record HandoffWorkspaceSnapshot(string Workspace, string? HeadCommit, string? Branch,
    string? GitStatus, IReadOnlyList<HandoffFileState> Files, DateTimeOffset CapturedAt,
    IReadOnlyList<string> Diagnostics);

public sealed record TaskHandoffRevision(string HandoffId, int Revision, string Workspace,
    TaskHandoffState State, TaskHandoffContent Content, HandoffWorkspaceSnapshot Snapshot,
    DateTimeOffset CreatedAt, string? ConfirmedBy, string ContentHash)
{
    [JsonIgnore]
    public bool IsIntact => ContentHash == ComputeHash(this);
    internal static string ComputeHash(TaskHandoffRevision item) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(item with { ContentHash = "" })));
}

/// <summary>Immutable revision history shared with the project-decision journal implementation.</summary>
public sealed class TaskHandoffStore : IAsyncDisposable
{
    private readonly RevisionJournal<TaskHandoffRevision> _journal;
    private TaskHandoffStore(RevisionJournal<TaskHandoffRevision> journal) => _journal = journal;

    public static async Task<TaskHandoffStore> OpenAsync(string path, CancellationToken cancellationToken = default)
    {
        var journal = await RevisionJournal<TaskHandoffRevision>.OpenAsync(path, (item, history) =>
        {
            Validate(item.Content, item.Snapshot, item.State == TaskHandoffState.Committed);
            var previous = history.LastOrDefault(h => h.HandoffId == item.HandoffId);
            if (!item.IsIntact || !Enum.IsDefined(item.State) || item.Revision != (previous?.Revision ?? 0) + 1
                || !SameWorkspace(item.Workspace, item.Snapshot.Workspace)
                || previous is not null && !SameWorkspace(previous.Workspace, item.Workspace)
                || item.State == TaskHandoffState.Committed && string.IsNullOrWhiteSpace(item.ConfirmedBy))
                throw new InvalidDataException("Invalid task handoff revision.");
        }, cancellationToken).ConfigureAwait(false);
        return new TaskHandoffStore(journal);
    }

    /// <summary>Persists a draft. A draft can be reviewed and edited, but cannot be used for continuation.</summary>
    public Task<TaskHandoffRevision> SaveDraftAsync(string workspace, string handoffId, int expectedRevision,
        TaskHandoffContent content, HandoffWorkspaceSnapshot snapshot, CancellationToken cancellationToken = default) =>
        WriteAsync(workspace, handoffId, expectedRevision, content, snapshot, null, cancellationToken);

    /// <summary>Explicitly confirms reviewed content against the latest draft revision. Concurrent edits are rejected.</summary>
    public Task<TaskHandoffRevision> CommitAsync(string workspace, string handoffId, int expectedRevision,
        TaskHandoffContent reviewedContent, HandoffWorkspaceSnapshot snapshot, string actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        return WriteAsync(workspace, handoffId, expectedRevision, reviewedContent, snapshot, actor, cancellationToken);
    }

    private Task<TaskHandoffRevision> WriteAsync(string workspace, string id, int expected,
        TaskHandoffContent content, HandoffWorkspaceSnapshot snapshot, string? actor, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspace);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (id.Length > 128 || id.Any(char.IsControl)) throw new ArgumentException("Invalid handoff ID.");
        Validate(content, snapshot, actor is not null);
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace));
        if (!SameWorkspace(normalized, snapshot.Workspace)) throw new ArgumentException("Snapshot workspace does not match.");
        // Snapshot caller-owned collections before asynchronous work, preserving immutable approval content.
        var frozenContent = JsonSerializer.Deserialize<TaskHandoffContent>(JsonSerializer.SerializeToUtf8Bytes(content))!;
        var frozenSnapshot = JsonSerializer.Deserialize<HandoffWorkspaceSnapshot>(JsonSerializer.SerializeToUtf8Bytes(snapshot))!;
        return _journal.AppendAsync(history =>
        {
            var latest = history.LastOrDefault(h => h.HandoffId == id);
            if (expected < 0 || (latest?.Revision ?? 0) != expected
                || latest is not null && !SameWorkspace(latest.Workspace, normalized))
                throw new InvalidOperationException("交接记录已变化或不属于当前工作区，请刷新后重试。");
            if (actor is not null && latest?.State != TaskHandoffState.Draft)
                throw new InvalidOperationException("请先生成或保存草稿，再确认交接。");
            var item = new TaskHandoffRevision(id, expected + 1, normalized,
                actor is null ? TaskHandoffState.Draft : TaskHandoffState.Committed,
                frozenContent, frozenSnapshot, DateTimeOffset.UtcNow, actor?.Trim(), "");
            return item with { ContentHash = TaskHandoffRevision.ComputeHash(item) };
        }, ct);
    }

    public async Task<IReadOnlyList<TaskHandoffRevision>> ListAsync(string workspace, CancellationToken cancellationToken = default) =>
        (await _journal.ReadAsync(cancellationToken).ConfigureAwait(false)).Where(h => SameWorkspace(h.Workspace, workspace))
            .GroupBy(h => h.HandoffId).Select(g => g.Last()).OrderByDescending(h => h.CreatedAt).ToArray();

    /// <summary>Reads one exact revision in one workspace. Never silently substitutes the latest revision.</summary>
    public async Task<TaskHandoffRevision?> ReadAsync(string workspace, string handoffId, int revision,
        CancellationToken cancellationToken = default) =>
        (await _journal.ReadAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(h => h.HandoffId == handoffId && h.Revision == revision && SameWorkspace(h.Workspace, workspace));

    public async Task<IReadOnlyList<TaskHandoffRevision>> GetHistoryAsync(string workspace, string handoffId,
        CancellationToken cancellationToken = default) =>
        (await _journal.ReadAsync(cancellationToken).ConfigureAwait(false))
            .Where(h => h.HandoffId == handoffId && SameWorkspace(h.Workspace, workspace)).Reverse().ToArray();

    internal static bool SameWorkspace(string a, string b) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static void Validate(TaskHandoffContent c, HandoffWorkspaceSnapshot snapshot, bool committing)
    {
        ArgumentNullException.ThrowIfNull(c);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (string.IsNullOrWhiteSpace(c.SourceSessionId) || c.SourceSessionId.Length > 128
            || string.IsNullOrWhiteSpace(c.Goal) || c.Goal.Length > 4000
            || c.Progress is null || c.Progress.Length > 8000 || c.NextStep is null || c.NextStep.Length > 4000
            || c.CompletionCriteria is null || c.RemainingWork is null || c.Blockers is null || c.Checks is null
            || c.Decisions is null || c.Sources is null || c.ReferencedFiles is null
            || c.CompletionCriteria.Count > 30 || c.RemainingWork.Count > 30 || c.Blockers.Count > 30
            || c.Checks.Count > 30 || c.Decisions.Count > 30 || c.Sources.Count > 30 || c.ReferencedFiles.Count > 100
            || c.CompletionCriteria.Concat(c.RemainingWork).Concat(c.Blockers).Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 4000)
            || c.Checks.Any(x => x is null || string.IsNullOrWhiteSpace(x.Command) || x.Command.Length > 2000 || !Enum.IsDefined(x.Status))
            || c.Decisions.Any(x => x is null || string.IsNullOrWhiteSpace(x.DecisionId) || x.Revision < 1)
            || c.Sources.Any(x => x is null || string.IsNullOrWhiteSpace(x.Reference) || string.IsNullOrWhiteSpace(x.Excerpt))
            || JsonSerializer.SerializeToUtf8Bytes(c).Length > 64 * 1024)
            throw new ArgumentException("交接字段无效或超出长度限制。");
        if (committing && (c.CompletionCriteria.Count == 0 || string.IsNullOrWhiteSpace(c.NextStep)
            || c.Sources.Count == 0 || c.Checks.Any(x => x.Status is HandoffCheckStatus.Passed or HandoffCheckStatus.Failed
                && (x.Evidence is null || string.IsNullOrWhiteSpace(x.Evidence.Reference) || string.IsNullOrWhiteSpace(x.Evidence.Excerpt)))))
            throw new ArgumentException("确认交接前请填写完成条件、下一步和来源；已通过或失败的检查必须附证据。");
        if (snapshot.Files is null || snapshot.Diagnostics is null || snapshot.Files.Count > 100
            || snapshot.Diagnostics.Count > 50 || snapshot.Diagnostics.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 2000)
            || snapshot.GitStatus?.Length > 16384 || JsonSerializer.SerializeToUtf8Bytes(snapshot).Length > 128 * 1024
            || snapshot.Files.Any(x => x is null || string.IsNullOrWhiteSpace(x.Path) || x.Path.Length > 1024 || Path.IsPathRooted(x.Path)
                || x.Path.Split('/', '\\').Any(part => part is ".." or ".git")))
            throw new ArgumentException("文件快照包含无效或越界路径。");
    }

    public ValueTask DisposeAsync() => _journal.DisposeAsync();
}
