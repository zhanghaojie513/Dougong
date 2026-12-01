using Dougong.Agent;
using Dougong.Ai;
using Dougong.Cli.Terminal;

namespace Dougong.Cli;

/// <summary>
/// REPL 斜杠命令：分发、帮助文案与 Tab 补全共用同一份命令清单，避免漂移。
/// </summary>
internal static class SlashCommands
{
    internal sealed record CommandSpec(string Name, string Description);

    /// <summary>全部对外斜杠命令（/help 与 Tab 补全的唯一真源）。</summary>
    internal static readonly CommandSpec[] Specs =
    [
        new("/status", "显示本次会话的完整配置（模型、路径、开关、内核、MCP）"),
        new("/exit", "退出（同 /quit）"),
        new("/history", "查看内存中的历史条数（会话日志以 JSONL 为准）"),
        new("/where", "显示当前会话文件与工作目录"),
        new("/usage", "显示本会话的 token 用量与调用次数"),
        new("/memory", "显示 L1 偏好记忆（含未启用的候选）"),
        new("/model", "列出全部 provider（/model <名字> 切换）"),
        new("/plan", "切换计划模式（先看计划再执行）"),
        new("/permission", "查看或切换权限预设（/permission <预设键>）"),
        new("/help", "显示本命令清单"),
    ];

    /// <summary>为行编辑器提供斜杠命令与参数补全候选。</summary>
    public static IReadOnlyList<string> Complete(
        string input,
        ProviderCatalog models,
        PermissionPresets permissions)
    {
        if (string.IsNullOrEmpty(input) || !input.StartsWith('/'))
            return [];

        if (input.StartsWith("/model ", StringComparison.OrdinalIgnoreCase))
        {
            var arg = input["/model ".Length..].TrimStart();
            return models.Providers
                .Select(p => p.Name)
                .Where(name => name.StartsWith(arg, StringComparison.OrdinalIgnoreCase))
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .Select(name => $"/model {name}")
                .ToList();
        }

        if (input.StartsWith("/permission ", StringComparison.OrdinalIgnoreCase))
        {
            var arg = input["/permission ".Length..].TrimStart();
            return permissions.Options()
                .Where(o => o.Selectable && o.Value.StartsWith(arg, StringComparison.OrdinalIgnoreCase))
                .Select(o => $"/permission {o.Value}")
                .ToList();
        }

        // 不含空格时补全命令名本身。
        if (!input.Contains(' '))
        {
            return Specs
                .Select(s => s.Name)
                .Append("/quit")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(name => name.StartsWith(input, StringComparison.OrdinalIgnoreCase))
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        return [];
    }

    /// <summary>执行斜杠命令；返回 false 表示用户请求退出会话。</summary>
    public static bool Handle(
        string input,
        List<AgentMessage> history,
        string sessionPath,
        UsageLedger ledger,
        string sessionId,
        SessionComposition composition,
        SwappableChatClient swappable,
        ProviderCatalog models,
        ActivityReporter activity,
        ref string activeProvider,
        ref string activeModel)
    {
        var trimmed = input.Trim();

        // /model 带参数，不能先 ToLowerInvariant 整串再匹配——
        // provider 名是用户起的，大小写有意义（虽然查找时忽略），
        // 但整串小写会让回显的名字与用户写的不一致。
        if (trimmed.StartsWith("/model", StringComparison.OrdinalIgnoreCase)
            && (trimmed.Length == "/model".Length || char.IsWhiteSpace(trimmed["/model".Length])))
        {
            HandleModelCommand(trimmed, swappable, models, activity, ref activeProvider, ref activeModel);
            return true;
        }

        if (trimmed.StartsWith("/permission", StringComparison.OrdinalIgnoreCase)
            && (trimmed.Length == "/permission".Length || char.IsWhiteSpace(trimmed["/permission".Length])))
        {
            HandlePermissionCommand(trimmed, composition);
            return true;
        }

        switch (trimmed.ToLowerInvariant())
        {
            case "/exit":
            case "/quit":
                return false;

            case "/help":
                foreach (var spec in Specs)
                {
                    var plain = $"  {spec.Name,-11} {spec.Description}";
                    Output.RichLine(
                        $"  [bold {Palette.Accent}]{Output.EscapeMarkup($"{spec.Name,-11}")}[/] [{Palette.Muted}]{Output.EscapeMarkup(spec.Description)}[/]",
                        plain);
                }
                return true;

            case "/history":
                Output.Line($"  内存历史 {history.Count} 条；持久化记录见会话 {sessionId}。");
                return true;

            case "/where":
                Output.Line($"  {sessionPath}");
                if (Output.Capability.Tier is not TerminalTier.Plain)
                    Output.Muted($"  工作区：{composition.MemoryWorkspace}");
                return true;

            case "/memory":
                PrintMemory(composition);
                return true;

            case "/usage":
                PrintUsage(ledger, sessionId);
                return true;

            case "/status":
                PrintStatus(sessionPath, sessionId, composition, activeProvider, activeModel);
                return true;

            // 计划模式：开了之后模型先提交计划、停下等审阅。
            // 审阅通过再敲一次 /plan 关掉，下一轮就能执行。
            case "/plan":
            {
                var mode = composition.PlanMode;
                if (mode.IsActive)
                {
                    mode.Disable();
                    Output.Line("  计划模式：已关闭。下一轮可以执行改动。");
                }
                else
                {
                    mode.Enable();
                    Output.Line("  计划模式：已开启。模型会先提交计划并停下等审阅。");
                    Output.Line("  看完计划后再敲 /plan 关闭，然后让它开始。");
                }

                return true;
            }

            default:
                Output.Line($"  未知命令：{input}");
                return true;
        }
    }

    private static void HandlePermissionCommand(string trimmed, SessionComposition composition)
    {
        var argument = trimmed.Length > "/permission".Length
            ? trimmed["/permission".Length..].Trim()
            : string.Empty;

        if (argument.Length == 0)
        {
            Output.KeyValue("  ", "当前策略", $"{Describe(composition.Permissions.Current)}（预设 {composition.Permissions.CurrentKey}）", Palette.Accent);
            Output.Line();
            foreach (var option in composition.Permissions.Options())
            {
                var isCurrent = option.Value == composition.Permissions.CurrentKey;
                var marker = isCurrent ? "→ " : "  ";
                var suffix = option.Selectable ? string.Empty : "（仅显示）";
                var plain = $"  {marker}{option.Value,-12} {option.Name}{suffix}";
                Output.RichLine(
                    isCurrent
                        ? $"  [bold {Palette.Accent}]{Output.EscapeMarkup($"{marker}{option.Value,-12}")}[/] {Output.EscapeMarkup(option.Name)}[{Palette.Muted}]{Output.EscapeMarkup(suffix)}[/]"
                        : $"  {Output.EscapeMarkup($"{marker}{option.Value,-12}")} {Output.EscapeMarkup(option.Name)}[{Palette.Muted}]{Output.EscapeMarkup(suffix)}[/]",
                    plain);
                if (option.Description is { Length: > 0 } description)
                    Output.Muted($"      {description}");
            }

            Output.Line();
            Output.Muted("  切换：/permission <预设键>");
            return;
        }

        try
        {
            var policy = composition.Permissions.SwitchAsync(argument)
                .GetAwaiter().GetResult();
            Output.Line($"  已切到 {argument}：{Describe(policy)}");
        }
        catch (ArgumentException ex)
        {
            Output.Line($"  {ex.Message}");
        }
    }

    /// <summary>把审批策略描述成一句人话。</summary>
    private static string Describe(ApprovalPolicy policy) => policy switch
    {
        ApprovalPolicy.AskAlways => "每次调用都询问",
        ApprovalPolicy.AskOnRisk => "写操作与命令询问，纯内存工具跳过",
        ApprovalPolicy.Never => "已知权限不询问；未知权限交给审批器",
        _ => policy.ToString(),
    };

    /// <summary><c>/model</c>：列出或切换 provider。</summary>
    private static void HandleModelCommand(
        string input,
        SwappableChatClient swappable,
        ProviderCatalog models,
        ActivityReporter activity,
        ref string activeProvider,
        ref string activeModel)
    {
        var argument = input.Length > "/model".Length
            ? input["/model".Length..].Trim()
            : string.Empty;

        if (argument.Length == 0)
        {
            PrintModelList(models, activeProvider);
            return;
        }

        var target = models.Find(argument);
        if (target is null)
        {
            Output.Line($"  没有名为 '{argument}' 的 provider。");
            PrintModelList(models, activeProvider);
            return;
        }

        var problems = new List<string>();

        if (string.IsNullOrWhiteSpace(target.Model))
        {
            problems.Add(
                $"没有配置 model（在配置文件的 [providers.{target.Name}] 段里加 "
                + "model = \"<模型名>\"）");
        }

        if (target.ApiKeyName is { Length: > 0 }
            && string.IsNullOrWhiteSpace(ChatClientFactory.ResolveApiKey(target)))
        {
            problems.Add("还没有密钥（重跑 dougong model 输入即可）");
        }

        if (problems.Count > 0)
        {
            Output.Line($"  provider '{target.Name}' 不能切换：");
            foreach (var problem in problems) Output.Line($"    · {problem}");
            return;
        }

        var next = ChatClientFactory.Create(target, OutboundHttp.Create(Log.Warning));
        var previous = swappable.Swap(next);
        activeProvider = target.Name;
        activeModel = target.Model!;

        // 同步更新底部状态栏显示的模型名与上下文窗口，避免切完模型状态栏仍显示旧名字。
        activity.UpdateModel(activeModel, target.ContextWindowTokens ?? 0);

        if (!ReferenceEquals(previous, next))
        {
            if (previous is IAsyncDisposable asyncDisposable)
                _ = asyncDisposable.DisposeAsync();
            else if (previous is IDisposable disposable)
                disposable.Dispose();
        }

        Output.Line($"  已切到 provider '{target.Name}'：{target.Model}"
            + $"（{target.Protocol}，{target.BaseUrl}）");
        Output.Line("  本次会话有效；退出后回到配置里的 default_provider。");
    }

    /// <summary>列出全部 provider 与当前选中项。</summary>
    private static void PrintModelList(ProviderCatalog models, string activeProvider)
    {
        Output.SectionTitle($"  provider 列表（来源：{models.SourcePath ?? "内置预设"}）：");
        Output.Line();

        foreach (var provider in models.Providers)
        {
            var active = string.Equals(provider.Name, activeProvider, StringComparison.OrdinalIgnoreCase);
            var marker = active ? "▶" : " ";
            var model = string.IsNullOrWhiteSpace(provider.Model) ? "未配置模型" : provider.Model;

            // **走 ResolveApiKey，不直接读环境变量**：凭据文件里存的密钥也要如实显示已设置。
            var hasKey = !string.IsNullOrWhiteSpace(ChatClientFactory.ResolveApiKey(provider));
            var (keyState, keyColor) = provider.ApiKeyName switch
            {
                null or "" => hasKey ? ("已设置", Palette.Ok) : ("无需密钥", Palette.Muted),
                { } name => hasKey ? ($"{name} 已设置", Palette.Ok) : ($"{name} 未设置", Palette.Warn),
            };

            var plain = $"  {marker} {provider.Name,-16} {model,-24} {provider.Protocol,-14} {keyState}";
            var namePart = active
                ? $"[bold {Palette.Accent}]{Output.EscapeMarkup($"{marker} {provider.Name,-16}")}[/]"
                : Output.EscapeMarkup($"{marker} {provider.Name,-16}");
            Output.RichLine(
                $"  {namePart} {Output.EscapeMarkup($"{model,-24}")} [{Palette.Muted}]{Output.EscapeMarkup($"{provider.Protocol,-14}")}[/] [{keyColor}]{Output.EscapeMarkup(keyState)}[/]",
                plain);
        }

        Output.Line();
        Output.Muted("  切换：/model <名字>");
        Output.Muted($"  配置文件：{ProviderConfigFile.DefaultPath}");
    }

    /// <summary>列出记忆产物（含未生效项及原因）。</summary>
    private static void PrintMemory(SessionComposition composition)
    {
        if (composition.MemoryStore is null)
        {
            Output.Line("  记忆未启用。设置 DOUGONG_MEMORY=1 开启。");
            Output.Line("  开启后，历史任务中的偏好会被注入后续对话——"
                + "这是外发数据流，因此默认关闭。");
            return;
        }

        var all = composition.MemoryStore.ReadArtifactsAsync().GetAwaiter().GetResult();
        if (all.Count == 0)
        {
            Output.Line("  记忆为空。");
            return;
        }

        Output.Line($"  记忆产物 {all.Count} 条（未生效项会说明原因）：");
        Output.Line();

        var now = DateTimeOffset.UtcNow;

        foreach (var artifact in all.Values
            .OrderByDescending(a => MemoryDiagnostics.WhyInactive(a, composition.MemoryWorkspace, now) is null)
            .ThenBy(a => a.Key, StringComparer.Ordinal))
        {
            var reason = MemoryDiagnostics.WhyInactive(
                artifact, composition.MemoryWorkspace, now);

            var badge = reason is null ? "[生效]" : "[未生效]";
            var badgeColor = reason is null ? Palette.Ok : Palette.Warn;
            Output.Badge("  ", badge, badgeColor, $" {artifact.Key} = {artifact.Value}");
            Output.Muted($"      状态 {artifact.State} · 版本 {artifact.Version}"
                + $" · 作用域 {artifact.Scope}"
                + (string.IsNullOrEmpty(artifact.Workspace) ? "" : $"({artifact.Workspace})"));
            Output.Muted($"      来源任务 {artifact.SourceTaskId}"
                + (artifact.ExpiresAt is { } expires ? $" · 有效至 {expires:yyyy-MM-dd HH:mm}" : ""));

            if (reason is not null) Output.Warn($"      原因：{reason}");
        }
    }

    /// <summary><c>/status</c>：本次会话的完整配置。</summary>
    private static void PrintStatus(
        string sessionPath,
        string sessionId,
        SessionComposition composition,
        string activeProvider,
        string activeModel)
    {
        Output.KeyValue("  ", "模型      ", $"{activeModel}（provider: {activeProvider}）", Palette.Accent);
        Output.KeyValue("  ", "会话      ", sessionId);
        Output.KeyValue("  ", "文件      ", sessionPath, Palette.Muted);
        Output.KeyValue("  ", "工作区    ", composition.MemoryWorkspace, Palette.Muted);
        Output.KeyValue("  ", "权限预设  ", $"{composition.Permissions.CurrentKey}（{Describe(composition.Permissions.Current)}）");
        Output.KeyValue("  ", "计划模式  ",
            composition.PlanMode.IsActive ? "已开启" : "关闭",
            composition.PlanMode.IsActive ? Palette.Ok : Palette.Muted);
        if (!string.IsNullOrWhiteSpace(composition.ReasoningEffort))
            Output.KeyValue("  ", "推理强度  ", composition.ReasoningEffort, Palette.Accent);
        Output.KeyValue("  ", "shell 工具",
            composition.ShellEnabled ? "已启用" : "未启用",
            composition.ShellEnabled ? Palette.Ok : Palette.Muted);
        Output.KeyValue("  ", "上下文压缩",
            composition.ContextWindow > 0 ? $"{composition.ContextWindow} tokens" : "未启用",
            composition.ContextWindow > 0 ? Palette.Ok : Palette.Muted);
        if (composition.ContextWindow > 0)
        {
            Output.Muted($"    策略    : 触发 {PercentText.Format(composition.TriggerRatio)}、"
                + $"保留 {PercentText.Format(composition.RetainRatio)}（DOUGONG_COMPACT_*_RATIO 可调）");
        }

        Output.KeyValue("  ", "L1 记忆   ",
            composition.Memory is null ? "未启用" : "已启用",
            composition.Memory is null ? Palette.Muted : Palette.Ok);
        Output.KeyValue("  ", "MCP server", $"{composition.McpServers.Count} 个");

        foreach (var server in composition.McpServers)
            Output.Muted($"    · {server.Name}");

        var capability = Output.Capability;
        Output.KeyValue("  ", "终端      ", $"{capability.Describe()}，主题 {Theme.CurrentName}");

        var tui = Environment.GetEnvironmentVariable("DOUGONG_TUI") is "0" or "false";
        var tuiState = tui
            ? "已关闭（DOUGONG_TUI=0）"
            : capability.SupportsDecoration ? "启用" : "不适用（当前档位）";
        Output.KeyValue("  ", "底部活动区", tuiState,
            !tui && capability.SupportsDecoration ? Palette.Ok : Palette.Muted);
    }

    private static void PrintUsage(UsageLedger ledger, string sessionId)
    {
        var summary = ledger.Summarize(sessionId);
        if (summary.Calls == 0)
        {
            Output.Muted("  本会话还没有模型调用。");
            return;
        }

        Output.KeyValue("  ", "调用      ", $"{summary.Calls} 次（失败 {summary.FailedCalls}）");
        Output.KeyValue("  ", "输入      ", $"{summary.InputTokens} tokens");
        Output.KeyValue("  ", "输出      ", $"{summary.OutputTokens} tokens");

        if (summary.TotalTokens is { } total)
            Output.KeyValue("  ", "合计      ", $"{total} tokens", Palette.Accent);
        else
            Output.KeyValue("  ", "合计      ", "未知（provider 没有报告用量）", Palette.Muted);

        if (summary.UnreportedCalls > 0)
        {
            Output.Warn(
                $"  ⚠ 未报告  : {summary.UnreportedCalls} 次调用没有用量数据，"
                + $"覆盖率 {PercentText.Format(summary.ReportedRatio)}");
        }

        Output.KeyValue("  ", "累计耗时  ", $"{summary.TotalElapsed.TotalSeconds:0.0}s");
        Output.Muted("  成本      : 未计算（依赖 provider 价目表，本层不猜单价）");
    }
}
