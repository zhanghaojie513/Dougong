using Dougong.Agent;
using Dougong.Cli.Terminal;

namespace Dougong.Cli;

/// <summary>
/// 离线会话浏览、搜索、改动清单与大纲投影（均不调用模型）。
/// </summary>
internal static class SessionBrowser
{
    /// <summary>读取会话列表。显示文件、序号范围与推导出的标题。</summary>
    public static async Task PrintListAsync(string sessionDir)
    {
        var sessions = SessionBranch.List(sessionDir);
        if (sessions.Count == 0)
        {
            Output.Line($"目录下没有会话：{sessionDir}");
            return;
        }

        var titles = new string[sessions.Count];
        for (var i = 0; i < sessions.Count; i++)
            titles[i] = await SessionTitle.ReadAsync(sessions[i].Path).ConfigureAwait(false);

        Output.Muted($"{"会话",-22} {"标题",-21} {"记录",5} {"序号范围",11}  {"最后写入",-19} 备注");
        for (var i = 0; i < sessions.Count; i++)
        {
            var session = sessions[i];
            var (note, noteColor) = session.IsUnreadable
                ? ("正在使用（另一个进程持有写租约）", Palette.Muted)
                : session.HasSequenceGap
                    ? ("序号缺口（不可续跑）", Palette.Warn)
                    : (string.Empty, Palette.Muted);

            var seqRange = $"{session.FirstSequence}..{session.LastSequence}";
            var timeText = $"{session.LastWriteUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}";
            var plain = $"{session.SessionId,-22} {PadDisplay(titles[i], 21)} {session.RecordCount,5} {seqRange,11}  {timeText}  {note}";
            var noteMarkup = note.Length == 0 ? string.Empty : $"[{noteColor}]{Output.EscapeMarkup(note)}[/]";
            Output.RichLine(
                $"[{Palette.Accent}]{Output.EscapeMarkup($"{session.SessionId,-22}")}[/] {Output.EscapeMarkup(PadDisplay(titles[i], 21))} {session.RecordCount,5} [{Palette.Muted}]{Output.EscapeMarkup($"{seqRange,11}  {timeText}")}[/]  {noteMarkup}",
                plain);
        }
    }

    /// <summary>列出某个会话每轮改了哪些文件。</summary>
    public static async Task<int> PrintChangesAsync(string sessionDir, string argument)
    {
        var path = ResolveSessionPath(sessionDir, argument);
        if (path is null)
        {
            Output.Line($"找不到会话：{argument}");
            return 3;
        }

        var turns = await WorkspaceChanges.ReadAsync(path).ConfigureAwait(false);
        if (turns.Count == 0)
        {
            Output.Line($"这个会话没有可解析的轮次：{Path.GetFileNameWithoutExtension(path)}");
            return 1;
        }

        var any = false;
        foreach (var turn in turns)
        {
            var paths = turn.DistinctPaths;
            if (paths.Count == 0) continue;

            any = true;
            Output.Line();
            Output.SectionTitle($"  第 {turn.Turn} 轮：{Truncate(turn.Prompt, 40)}");
            foreach (var changed in paths) Output.Line($"    · {changed}");
        }

        if (!any)
        {
            Output.Muted("这个会话没有写入过文件。");
            return 0;
        }

        Output.Line();
        Output.Muted("（清单来自写工具的参数；shell 命令与手动改动不在其中）");
        return 0;
    }

    /// <summary>打印轮次大纲：每一轮用户问了什么、模型答了什么。</summary>
    public static async Task<int> PrintOutlineAsync(string sessionDir, string argument)
    {
        var path = ResolveSessionPath(sessionDir, argument);
        if (path is null)
        {
            Output.Line($"找不到会话：{argument}");
            return 3;
        }

        var state = await SessionProjector.ProjectAsync(new TurnOutlineProjection(), path)
            .ConfigureAwait(false);

        if (state.Entries.Count == 0 && state.Draft is null)
        {
            Output.Line($"这个会话没有可解析的轮次：{Path.GetFileNameWithoutExtension(path)}");
            return 1;
        }

        Output.SectionTitle($"会话 {Path.GetFileNameWithoutExtension(path)}：共 {state.Entries.Count} 轮"
            + (state.Draft is null ? string.Empty : "（另有 1 轮未结束）"));
        Output.Line();

        foreach (var entry in state.Entries)
        {
            var plain = $"  #{entry.Sequence,-5} 第 {entry.Turn} 轮  {entry.Prompt}";
            Output.RichLine(
                $"  [{Palette.Muted}]#{entry.Sequence,-5}[/] [{Palette.Accent}]第 {entry.Turn} 轮[/]  {Output.EscapeMarkup(entry.Prompt)}",
                plain);
            foreach (var line in entry.Response)
                Output.Muted($"         │ {line}");
        }

        if (state.Draft is { } draft)
        {
            var plain = $"  #{draft.Sequence,-5} 第 {draft.Turn} 轮  {draft.Prompt}（未结束）";
            Output.RichLine(
                $"  [{Palette.Muted}]#{draft.Sequence,-5}[/] [{Palette.Warn}]第 {draft.Turn} 轮[/]  {Output.EscapeMarkup(draft.Prompt)}[{Palette.Warn}]（未结束）[/]",
                plain);
        }

        Output.Line();
        Output.Muted("跳到某一轮：dougong --resume <会话>");

        return 0;
    }

    /// <summary>在会话历史里搜索关键词，列出命中位置。</summary>
    public static async Task<int> SearchAsync(string sessionDir, string query)
    {
        var result = await SessionSearch.SearchAsync(sessionDir, query)
            .ConfigureAwait(false);

        if (result.HitCount == 0)
        {
            Output.Line($"没有命中：{query}（扫过 {result.SessionsScanned} 个会话）");
            return 1;
        }

        Output.SectionTitle($"命中 {result.HitCount} 条（扫过 {result.SessionsScanned} 个会话）");
        Output.Line();

        string? lastSession = null;
        foreach (var hit in result.Hits)
        {
            if (hit.SessionId != lastSession)
            {
                if (lastSession is not null) Output.Line();
                Output.Accent($"  {hit.SessionId}");
                lastSession = hit.SessionId;
            }

            var plain = $"    #{hit.Sequence,-4} {hit.Speaker}  {hit.Snippet}";
            Output.RichLine(
                $"    [{Palette.Muted}]#{hit.Sequence,-4} {Output.EscapeMarkup(hit.Speaker)}[/]  {Output.EscapeMarkup(hit.Snippet)}",
                plain);
        }

        if (result.Truncated)
        {
            Output.Line();
            Output.Muted($"（已达上限 {SessionSearch.DefaultLimit} 条，用更具体的关键词缩小范围）");
        }

        Output.Line();
        Output.Muted("跳到某条：dougong --resume <会话>");

        return 0;
    }

    /// <summary>把命令行参数解析成会话文件路径；接受完整路径、会话标识或序号（1 = 最新）。</summary>
    public static string? ResolveSessionPath(string sessionDir, string argument)
    {
        if (File.Exists(argument)) return Path.GetFullPath(argument);

        var candidate = Path.Combine(sessionDir, argument + ".jsonl");
        if (File.Exists(candidate)) return candidate;

        if (int.TryParse(argument, out var index) && index >= 1)
        {
            var sessions = SessionBranch.List(sessionDir);
            if (index <= sessions.Count) return sessions[index - 1].Path;
        }

        return null;
    }

    /// <summary>重放会话；失败时打印原因并返回 null。</summary>
    public static async Task<RecoveredSession?> ReplayAsync(string path)
    {
        try
        {
            await using var store = await JsonlAgentStore.OpenAsync(
                path, Path.GetFileNameWithoutExtension(path)).ConfigureAwait(false);
            return await SessionRecovery.ReplayAsync(store).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or StoreCommitException)
        {
            Console.Error.WriteLine($"无法读取会话 {path}：{ex.Message}");
            return null;
        }
    }

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";

    private static string PadDisplay(string text, int width)
    {
        var visible = DisplayWidth.Of(text);
        return visible >= width ? text : text + new string(' ', width - visible);
    }
}
