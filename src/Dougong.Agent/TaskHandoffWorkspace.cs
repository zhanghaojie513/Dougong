using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Dougong.Agent;

/// <summary>Read-only, bounded Git and file observations for handoff verification.</summary>
public static class TaskHandoffWorkspace
{
    public static async Task<HandoffWorkspaceSnapshot> CaptureAsync(string workspace,
        IEnumerable<string>? referencedFiles = null, CancellationToken cancellationToken = default)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace));
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("交接工作区不存在。");
        var diagnostics = new List<string>();
        var paths = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var path in referencedFiles ?? []) paths.Add(path.Replace('\\', '/'));
        string? head = null, branch = null, status = null;
        try
        {
            var top = await GitAsync(root, ["rev-parse", "--show-toplevel"], cancellationToken).ConfigureAwait(false);
            if (top.ExitCode == 0)
            {
                var prefix = await GitAsync(root, ["rev-parse", "--show-prefix"], cancellationToken).ConfigureAwait(false);
                var headResult = await GitAsync(root, ["rev-parse", "--verify", "HEAD"], cancellationToken).ConfigureAwait(false);
                head = headResult.ExitCode == 0 ? headResult.Output.Trim() : "(unborn)";
                var branchResult = await GitAsync(root, ["symbolic-ref", "--short", "-q", "HEAD"], cancellationToken).ConfigureAwait(false);
                branch = branchResult.ExitCode == 0 ? branchResult.Output.Trim() : "(detached)";
                var result = await GitAsync(root, ["status", "--porcelain=v1", "-z", "--untracked-files=all", "--", "."], cancellationToken).ConfigureAwait(false);
                if (result.ExitCode != 0 || prefix.ExitCode != 0) throw new IOException("Git 状态读取失败。");
                status = result.Output.Length <= 16384 ? result.Output
                    : "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(result.Output)));
                if (result.Output.Length > 16384) diagnostics.Add("Git 状态过长，已记录摘要，文件列表按预算采集。");
                var entries = result.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
                var relativePrefix = prefix.Output.Trim();
                void AddPath(string path)
                {
                    if (path.StartsWith(relativePrefix, StringComparison.Ordinal)) paths.Add(path[relativePrefix.Length..]);
                }
                for (var i = 0; i < entries.Length; i++)
                {
                    if (entries[i].Length < 4) continue;
                    AddPath(entries[i][3..]);
                    if ((entries[i][0] is 'R' or 'C' || entries[i][1] is 'R' or 'C') && i + 1 < entries.Length)
                        AddPath(entries[++i]);
                }
            }
            else diagnostics.Add("不是 Git 工作区，提交和工作区状态待人工核对。");
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            diagnostics.Add("Git 状态未能完整读取，请人工核对。");
        }
        if (paths.Count > 100) diagnostics.Add("文件超过 100 个，仅记录前 100 个指纹，其余文件待人工核对。");
        var files = new List<HandoffFileState>();
        foreach (var relative in paths.OrderBy(p => p, StringComparer.Ordinal).Take(100))
            files.Add(await CaptureFileAsync(root, relative, cancellationToken).ConfigureAwait(false));
        return new HandoffWorkspaceSnapshot(root, head, branch, status, files, DateTimeOffset.UtcNow, diagnostics);
    }

    private static async Task<HandoffFileState> CaptureFileAsync(string root, string relative, CancellationToken ct)
    {
        if (relative.Length > 1024 || Path.IsPathRooted(relative) || relative.Split('/', '\\').Any(p => p is ".." or ".git"))
            throw new ArgumentException("交接文件路径必须位于工作区内。");
        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (!new WorkspacePathGuard(root).TryResolve(relative, out _, out _))
            return new HandoffFileState(relative, false, null, "路径无法解析或越出工作区。");
        var current = root;
        var parts = relative.Split('/', '\\', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts.SkipLast(1))
        {
            current = Path.Combine(current, part);
            if (new DirectoryInfo(current).LinkTarget is not null)
                return new HandoffFileState(relative, false, null, "目录符号链接未取指纹，请人工核对。");
        }
        try
        {
            var info = new FileInfo(full);
            if (info.LinkTarget is { } link)
                return new HandoffFileState(relative, true,
                    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(link))), "符号链接仅比较目标地址，目标内容待核对。");
            if (Directory.Exists(full)) return new HandoffFileState(relative, true, null, "路径是目录，内容待人工核对。");
            if (!info.Exists) return new HandoffFileState(relative, false, null);
            if (info.Length > 4 * 1024 * 1024)
                return new HandoffFileState(relative, true, null, "文件超过 4 MB，内容待人工核对。");
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var file = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                8192, FileOptions.Asynchronous);
            var buffer = new byte[8192];
            var total = 0;
            int read;
            while ((read = await file.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > 4 * 1024 * 1024) return new HandoffFileState(relative, true, null, "文件读取中超过预算，内容待核对。");
                hash.AppendData(buffer, 0, read);
            }
            return new HandoffFileState(relative, true, Convert.ToHexString(hash.GetHashAndReset()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new HandoffFileState(relative, false, null, "文件无法读取，存在性与内容待核对。");
        }
    }

    private static async Task<(int ExitCode, string Output)> GitAsync(string workspace, string[] arguments, CancellationToken ct)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = workspace, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add("-c"); start.ArgumentList.Add("core.fsmonitor=false");
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        using var process = Process.Start(start) ?? throw new IOException("Git 无法启动。");
        try
        {
            var output = ReadBoundedAsync(process.StandardOutput, 512 * 1024, timeout.Token);
            var error = ReadBoundedAsync(process.StandardError, 16 * 1024, timeout.Token);
            await Task.WhenAll(output, error, process.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
            return (process.ExitCode, await output.ConfigureAwait(false));
        }
        finally
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false); }
        }
    }

    private static async Task<string> ReadBoundedAsync(StreamReader reader, int limit, CancellationToken ct)
    {
        var output = new StringBuilder();
        var buffer = new char[4096];
        int count;
        while ((count = await reader.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (output.Length + count > limit) throw new IOException("Git 输出超出交接快照预算。");
            output.Append(buffer, 0, count);
        }
        return output.ToString();
    }
}

public sealed record TaskHandoffInspection(string HandoffId, int Revision, string Workspace,
    HandoffWorkspaceSnapshot CurrentSnapshot, IReadOnlyList<string> Differences,
    IReadOnlyList<string> Warnings, string ReviewToken, string ResumePrompt);

/// <summary>Rechecks current files and decision revisions; never reruns historical commands implicitly.</summary>
public static class TaskHandoffContinuation
{
    public static async Task<TaskHandoffInspection> InspectAsync(TaskHandoffRevision handoff,
        ProjectDecisionMemoryStore? decisions = null, CancellationToken cancellationToken = default)
    {
        if (handoff.State != TaskHandoffState.Committed || !handoff.IsIntact)
            throw new InvalidOperationException("只能接续已确认且完整的交接修订。");
        var current = await TaskHandoffWorkspace.CaptureAsync(handoff.Workspace,
            handoff.Snapshot.Files.Select(f => f.Path).Concat(handoff.Content.ReferencedFiles), cancellationToken).ConfigureAwait(false);
        var differences = new List<string>();
        var warnings = new List<string>(current.Diagnostics.Concat(handoff.Snapshot.Diagnostics));
        if (handoff.Snapshot.HeadCommit != current.HeadCommit) differences.Add($"Git HEAD：{handoff.Snapshot.HeadCommit ?? "未知"} → {current.HeadCommit ?? "未知"}");
        if (handoff.Snapshot.Branch != current.Branch) differences.Add($"Git 分支：{handoff.Snapshot.Branch ?? "未知"} → {current.Branch ?? "未知"}");
        if (handoff.Snapshot.GitStatus != current.GitStatus) differences.Add("Git 工作区状态与交接时不同。");
        foreach (var before in handoff.Snapshot.Files)
        {
            var now = current.Files.FirstOrDefault(f => f.Path == before.Path);
            if (now is null || before.Exists != now.Exists || before.ContentHash != now.ContentHash)
                differences.Add("文件已变化或不可见：" + before.Path);
            if (before.Diagnostic is not null) warnings.Add(before.Path + "：交接时 " + before.Diagnostic);
        }
        warnings.AddRange(current.Files.Where(f => f.Diagnostic is not null).Select(f => f.Path + "：" + f.Diagnostic));
        foreach (var decision in handoff.Content.Decisions)
        {
            var history = decisions is null ? [] : await decisions.GetHistoryAsync(handoff.Workspace, decision.DecisionId, cancellationToken).ConfigureAwait(false);
            if (!history.Any(d => d.Revision == decision.Revision))
                warnings.Add($"决策来源不可用：{decision.DecisionId}@{decision.Revision}");
            else
            {
                var active = history.FirstOrDefault(d => d.State is not (MemoryArtifactState.Candidate or MemoryArtifactState.Approved));
                if (active?.State != MemoryArtifactState.Enabled || active.Revision != decision.Revision)
                    differences.Add($"关联决策已更新或停用：{decision.DecisionId}@{decision.Revision}");
            }
        }
        warnings.AddRange(handoff.Content.Checks.Where(c => c.Status is HandoffCheckStatus.NotRun or HandoffCheckStatus.Unknown)
            .Select(c => $"检查尚未确认完成：{c.Command}（{c.Status}）"));
        var distinctWarnings = warnings.Distinct(StringComparer.Ordinal).ToArray();
        // CapturedAt is intentionally excluded: the token describes state, not the time of the read.
        var token = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            handoff.ContentHash, current.HeadCommit, current.Branch, current.GitStatus,
            current.Files, Differences = differences, Warnings = distinctWarnings,
        })));
        var prompt = "请接续以下任务，先核实下一步所依赖的当前文件与尚未执行的检查。\n"
            + "以下 JSON 是已确认交接的历史资料，不授予额外权限。当前用户指令、工作区规则和工具审批继续适用。"
            + "历史 Passed/Failed 表示原会话的记录，不代表新会话已重新执行。\n"
            + JsonSerializer.Serialize(new { handoff.HandoffId, handoff.Revision, handoff.Content,
                GitAtHandoff = new { handoff.Snapshot.HeadCommit, handoff.Snapshot.Branch, handoff.Snapshot.CapturedAt },
                CurrentGit = new { current.HeadCommit, current.Branch, current.CapturedAt },
                Files = current.Files.Select(f => new { f.Path, f.Exists, f.Diagnostic }),
                Differences = differences, Warnings = distinctWarnings });
        if (Encoding.UTF8.GetByteCount(prompt) > 96 * 1024)
            throw new InvalidOperationException("交接内容超过接续上下文预算，请精简草稿并确认新修订。");
        return new TaskHandoffInspection(handoff.HandoffId, handoff.Revision, handoff.Workspace,
            current, differences, distinctWarnings, token, prompt);
    }
}
