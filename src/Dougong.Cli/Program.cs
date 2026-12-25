using System.Runtime.InteropServices;
using System.Text;
using Dougong.Agent;
using Dougong.Ai;
using Dougong.Cli.Terminal;
using Dougong.Hosting;
using Dougong.Mcp;

namespace Dougong.Cli;

/// <summary>
/// headless 参考宿主：把 Agent 契约、循环、提交屏障、审批与压缩接到一个可运行的 REPL。
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        // 输出一律用 UTF-8，不跟随控制台代码页（中文 Windows 默认 936 会把汉字写成 GBK）。
        // 必须在任何输出之前执行。
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (Exception)
        {
            // 有的宿主拒绝设编码。保持原样：乱码好过因为设不了而崩掉。
        }

        // ACP 模式：作为 Agent 端被外部客户端驱动，stdout 归协议所有。
        if (args.Contains("--acp"))
            return await AcpEntry.RunAsync();

        if (args is ["harness", ..]) return await PackageHarness.RunAsync(args[1..]);

        // 子命令 `dougong model`：配置模型并写回配置文件。
        // 必须排在 --help 与未知参数检查之前。
        if (args.Length > 0 && args[0] == "model")
            return ModelCommand.Run(args[1..]);

        if (args.Contains("--version") || args.Contains("-v"))
        {
            Output.Line($"dougong {ProductInfo.Version}");
            return 0;
        }

        // --help 必须排在 provider 配置检查之前。
        // 一个刚装完工具的人第一件事就是敲 --help——那时他还没配 provider，
        // 若在这里先报"缺少 provider 配置"，他连有哪些命令都不知道。
        if (args.Contains("--help") || args.Contains("-h"))
        {
            PrintHelp();
            return 0;
        }

        // 自检必须在读取 provider 配置之前：它的用途正是诊断"配置不全导致跑不起来"，
        // 如果放在后面，缺配置时会先退出 2，自检永远跑不到。
        if (args.Contains("--doctor"))
            return await Doctor.RunAsync();

        // 信息包也排在 provider 配置检查之前：它要能用于"配置不完整"的场景。
        if (args.Contains("--report"))
        {
            Output.Line(await DiagnosticBundle.BuildAsync());
            return 0;
        }

        // 会话浏览与搜索也不调用模型，必须排在 provider 检查之前。
        var sessionBrowseDir = DougongHome.SessionsDirectory;

        if (args.Contains("--list"))
        {
            await SessionBrowser.PrintListAsync(sessionBrowseDir);
            return 0;
        }

        if (FindArg(args, "--search") is { } searchQuery)
            return await SessionBrowser.SearchAsync(sessionBrowseDir, searchQuery);

        if (FindArg(args, "--changes") is { } changesArg)
            return await SessionBrowser.PrintChangesAsync(sessionBrowseDir, changesArg);

        if (FindArg(args, "--outline") is { } outlineArg)
            return await SessionBrowser.PrintOutlineAsync(sessionBrowseDir, outlineArg);

        // 未知参数必须在读 provider 配置之前报出来，防止拼错开关静默启动对话。
        if (FindUnknownArgument(args) is { } unknown)
        {
            Console.Error.WriteLine($"未知参数：{unknown}");
            Console.Error.WriteLine();
            Console.Error.WriteLine("可用参数：--help --version --doctor --report --acp --list");
            Console.Error.WriteLine("          --resume <会话>  --branch <会话> [--at N]  --search <关键词>");
            Console.Error.WriteLine("          --changes <会话>  --outline <会话>");
            Console.Error.WriteLine();
            Console.Error.WriteLine("若想看完整说明：dougong --help");
            return 2;
        }

        // provider 来源：配置文件为主，环境变量整体覆盖（见 ChatClientFactory.TryResolve）。
        var resolveError = ChatClientFactory.TryResolve(null, out var catalog, out _);
        if (resolveError is not null)
        {
            Console.Error.WriteLine($"provider 配置有问题：{resolveError}");
            Console.Error.WriteLine("运行 dougong --doctor 查看完整诊断。");
            return 2;
        }

        if (catalog is null)
        {
            Console.Error.WriteLine("没有可用的 provider。二选一：");
            Console.Error.WriteLine($"  · 写配置文件 {ProviderConfigFile.DefaultPath}（推荐，见 --help）");
            Console.Error.WriteLine("  · 或设 DOUGONG_PROVIDER_BASE / MODEL / KEY 环境变量");
            return 2;
        }

        var config = catalog.Selected;
        if (string.IsNullOrWhiteSpace(config.Model))
        {
            Console.Error.WriteLine($"provider '{config.Name}' 没有配置 model。");
            Console.Error.WriteLine(
                $"在配置文件里给 [providers.{config.Name}] 加一行 model = \"<模型名>\"，"
                + "或设 DOUGONG_PROVIDER_MODEL。");
            return 2;
        }

        if (config.ApiKeyName is { Length: > 0 }
            && string.IsNullOrWhiteSpace(ChatClientFactory.ResolveApiKey(config)))
        {
            Console.Error.WriteLine($"provider '{config.Name}' 还没配密钥。");
            Console.Error.WriteLine("  重跑 dougong model 会提示你粘贴密钥，之后自动保存。");
            return 2;
        }

        var workspace = Environment.GetEnvironmentVariable("DOUGONG_WORKSPACE") ?? Directory.GetCurrentDirectory();
        var sessionDir = DougongHome.SessionsDirectory;

        var sessionId = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss");
        var sessionPath = Path.Combine(sessionDir, $"{sessionId}.jsonl");
        IReadOnlyList<AgentMessage> history = [];

        if (FindArg(args, "--resume") is { } resumeArg)
        {
            var resolved = SessionBrowser.ResolveSessionPath(sessionDir, resumeArg);
            if (resolved is null)
            {
                Console.Error.WriteLine($"找不到会话：{resumeArg}");
                return 3;
            }

            var recovered = await SessionBrowser.ReplayAsync(resolved);
            if (recovered is null) return 3;

            if (recovered.DescribeBlockingReason() is { } blocking)
            {
                Console.Error.WriteLine($"拒绝恢复会话：{blocking}");
                return 4;
            }

            sessionPath = resolved;
            sessionId = Path.GetFileNameWithoutExtension(resolved);
            history = recovered.HistoryForResume;

            Output.Line($"已恢复会话：{sessionId}（{history.Count} 条历史）");
        }

        if (FindArg(args, "--branch") is { } branchArg)
        {
            var resolved = SessionBrowser.ResolveSessionPath(sessionDir, branchArg);
            if (resolved is null)
            {
                Console.Error.WriteLine($"找不到会话：{branchArg}");
                return 3;
            }

            var recovered = await SessionBrowser.ReplayAsync(resolved);
            if (recovered is null) return 3;

            if (recovered.DescribeBlockingReason() is { } blocking)
            {
                Console.Error.WriteLine($"拒绝分支：{blocking}");
                return 4;
            }

            long? at = long.TryParse(FindArg(args, "--at"), out var parsedAt) ? parsedAt : null;
            var branchId = $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}";
            var branchPath = Path.Combine(sessionDir, $"{branchId}.jsonl");

            BranchResult result;
            try
            {
                result = await SessionBranch.CreateAsync(resolved, branchPath, branchId, at);
            }
            catch (InvalidOperationException ex)
            {
                Console.Error.WriteLine($"分支失败：{ex.Message}");
                return 4;
            }

            Output.Line($"已从 #{result.LastSequence} 分支：{branchId}（{result.RecordCount} 条）");
            sessionPath = result.Path;
            sessionId = result.SessionId;

            var forked = await SessionBrowser.ReplayAsync(result.Path);
            history = forked?.HistoryForResume ?? [];
        }

        var shellEnabled = SecuritySwitches.Current.Shell;
        var contextWindow = config.ContextWindowTokens is { } configuredWindow and > 0
            ? configuredWindow
            : int.TryParse(
                Environment.GetEnvironmentVariable("DOUGONG_CONTEXT_WINDOW"), out var window)
                && window > 0
                ? window
                : 0;

        var policy = SessionComposition.TryReadCompactionRatios(
                out var triggerRatio, out var retainRatio, out _)
            ? $"；触发 {PercentText.Format(triggerRatio)} / 保留 {PercentText.Format(retainRatio)}"
            : string.Empty;

        Output.ClearScreenForStartup();

        var plainBanner = new[]
        {
            $"dougong {ProductInfo.Version}  模型={config.Model}  协议={config.Protocol}",
            $"工作区={workspace}",
            $"会话={sessionPath}",
            $"shell 工具={(shellEnabled ? "已启用" : "未启用（DOUGONG_SHELL=1 开启）")}",
            contextWindow > 0
                ? $"上下文压缩=已启用（窗口 {contextWindow} tokens{policy}）"
                : "上下文压缩=未启用（用 dougong model 选模型，或设 DOUGONG_CONTEXT_WINDOW）",
        };

        if (Output.Capability.Tier is TerminalTier.Plain)
        {
            Banner.Print(
                version: ProductInfo.Version,
                model: config.Model,
                protocol: config.Protocol.ToString(),
                workspace: workspace,
                plainLines: plainBanner);
        }

        await using var store = await JsonlAgentStore.OpenAsync(sessionPath, sessionId)
            .ConfigureAwait(false);

        Output.Line(
            $"durability={DurabilityText.Tag(store.Durability)}（{DurabilityText.Describe(store.Durability)}）");
        if (DurabilityText.NeedsWarning(store.Durability))
            Output.Line("  ⚠ 该存储不保留会话：退出后无法恢复。");

        var ledger = new UsageLedger();
        IToolApprover approver = AutoApproveApprover.IsEnabled
            ? new AutoApproveApprover()
            : new ConsoleApprover();
        var swappable = new SwappableChatClient(ChatClientFactory.Create(config, OutboundHttp.Create(Log.Warning)));
        var models = catalog;
        var activeProvider = config.Name;
        var activeModel = config.Model;

        var composition = await SessionComposition.CreateAsync(
            sessionId, workspace, swappable, approver,
            SessionComposition.ResolveMemoryDirectory(sessionDir),
            contextWindow: config.ContextWindowTokens,
            requestOutputReserve: null,
            sessionLogPath: sessionPath,
            reasoningEffort: config.ReasoningEffort);
        var useKernel = Environment.GetEnvironmentVariable("DOUGONG_KERNEL") is not "0" and not "false";

        Log.Information($"日志级别={Log.CurrentThreshold}（DOUGONG_LOG 控制）");
        Log.Information($"会话={sessionId} 工作区={workspace}");
        Log.Information($"存储={store.Durability} 记忆={(composition.Memory is null ? "关闭" : "启用")}");
        Log.Information($"内核接线={(useKernel ? "启用" : "禁用")} "
            + $"压缩={(composition.ContextWindow > 0 ? composition.ContextWindow.ToString() : "关闭")} "
            + $"shell={(composition.ShellEnabled ? "启用" : "关闭")} "
            + $"MCP={composition.McpServers.Count} 个");

        IAgentRuntime runtime;
        IReadOnlyList<McpToolRegistry> mcpRegistries = [];
        IReadOnlyList<ModelContextProtocol.Client.McpClient> mcpClients = [];
        KernelAgentHost? kernelHost = null;
        IToolDispatcher? panelDispatcher = null;

        try
        {
            if (useKernel)
            {
                kernelHost = await KernelAgentHost.CreateAsync(
                    store,
                    async (resolvedApprover, resolvedStore, ct) =>
                    {
                        var built = composition.CreateDispatcher(resolvedApprover, resolvedStore);
                        built.Register(new ConsoleElicitationTool());
                        var (registries, clients) = await composition
                            .ConnectMcpAsync(built, Console.Out, ct)
                            .ConfigureAwait(false);
                        mcpRegistries = registries;
                        mcpClients = clients;
                        return built;
                    },
                    (resolvedDispatcher, resolvedStore) =>
                        composition.CreateRuntime(resolvedDispatcher, resolvedStore, ledger),
                    approver).ConfigureAwait(false);

                runtime = kernelHost.ResolveRuntime();
                panelDispatcher = kernelHost.ResolveDispatcherView();
                Output.Line("kernel=enabled（运行能力由内核解析，每次回合取租约）");
            }
            else
            {
                Output.Line("kernel=disabled（DOUGONG_KERNEL=0，直连路径）");
                var dispatcher = composition.CreateDispatcher(store);
                dispatcher.Register(new ConsoleElicitationTool());
                var (registries, clients) = await composition
                    .ConnectMcpAsync(dispatcher, Console.Out)
                    .ConfigureAwait(false);
                mcpRegistries = registries;
                mcpClients = clients;
                panelDispatcher = dispatcher;
                runtime = composition.CreateRuntime(dispatcher, store, ledger);
            }
        }
        catch (Exception ex) when (useKernel)
        {
            Console.Error.WriteLine($"内核接线失败：{ex.GetType().Name}: {ex.Message}");
            return 3;
        }

        runtime = composition.ObserveLongTasks(runtime);

        if (Output.Capability.Tier is not TerminalTier.Plain)
        {
            Banner.Print(
                version: ProductInfo.Version,
                model: config.Model,
                protocol: config.Protocol.ToString(),
                workspace: workspace,
                plainLines: plainBanner,
                summary: BuildStartupSummary(
                    config, composition, workspace, sessionId, panelDispatcher));

            Output.Line("输入消息开始，或 /help 查看命令。");
            Output.Muted("Tip: 用 /where 看当前会话与工作区，用 /status 看模型与终端，Tab 可补全命令。");
            Output.Line();
        }
        else if (composition.McpServers.Count == 0)
        {
            Output.Line("MCP：未配置（DOUGONG_MCP_SERVERS 开启）");
        }

        var messages = new List<AgentMessage>(history);
        var turn = 0;

        var tuiRequested = Environment.GetEnvironmentVariable("DOUGONG_TUI") is not ("0" or "false");
        var showReasoning = SecuritySwitches.Current.ShowReasoning;

        using var liveRegion = LiveRegion.Create(
            Output.Capability,
            force: tuiRequested ? null : false,
            sizeProbe: TryReadConsoleSize);

        var contextTokens = -1;

        await using var activity = new ActivityReporter(
            liveRegion,
            activeModel,
            composition.ContextWindow,
            () => contextTokens >= 0 ? contextTokens : null);

        Output.LiveRegion = liveRegion;
        Output.Activity = activity;

        // Unix 终端窗口缩放时同步重设底部三行块与 DECSTBM 滚动区。
        PosixSignalRegistration? winch = null;
        if (!OperatingSystem.IsWindows() && liveRegion.IsActive)
        {
            try
            {
                winch = PosixSignalRegistration.Create(PosixSignal.SIGWINCH, _ =>
                {
                    if (liveRegion.RefreshSize())
                        Output.Refresh();
                });
            }
            catch (PlatformNotSupportedException)
            {
                // 宿主不支持 SIGWINCH：退回每次输入/重绘前轮询尺寸。
            }
        }

        activity.ShowIdle();

        var lineEditor = new LineEditor(
            prefix => SlashCommands.Complete(prefix, models, composition.Permissions));

        CancellationTokenSource? abortCts = null;

        ConsoleCancelEventHandler onCancelKey = (_, e) =>
        {
            var current = abortCts;

            if (current is null || current.IsCancellationRequested)
            {
                // 已经在取消中（或当前空闲）：走默认行为终止进程。
                return;
            }

            e.Cancel = true;
            current.Cancel();

            Output.Line();
            Output.Muted("  已请求取消（再按一次 Ctrl+C 退出）");
        };

        Console.CancelKeyPress += onCancelKey;

        try
        {
            while (true)
            {
                var input = lineEditor.ReadLine(liveRegion, "> ");
                if (input is null) break;
                if (string.IsNullOrWhiteSpace(input)) continue;

                liveRegion.CommitPrompt(input);

                if (input.StartsWith('/'))
                {
                    if (!SlashCommands.Handle(
                            input, messages, sessionPath, ledger, sessionId, composition,
                            swappable, models, activity, ref activeProvider, ref activeModel))
                    {
                        abortCts?.Cancel();
                        break;
                    }
                    continue;
                }

                turn++;
                Log.Debug($"turn-{turn} 开始，历史 {messages.Count} 条，输入 {input.Length} 字符");

                abortCts?.Dispose();
                abortCts = new CancellationTokenSource();

                var request = new AgentRunRequest(sessionId, $"turn-{turn}", messages, input);
                var assistantText = new StringBuilder();
                var wroteReasoning = false;
                var turnStartedAt = System.Diagnostics.Stopwatch.StartNew();

                var deferToolLines = Output.Capability.SupportsDecoration;
                var deferredTools = new List<(string ToolId, ToolDispatchResult Result)>();

                try
                {
                    activity.StartTurn();

                    await foreach (var evt in runtime.RunAsync(request, abortCts!.Token))
                    {
                        activity.OnEvent(evt);

                        switch (evt)
                        {
                            case AgentEvent.ContextUsageReported usage:
                                contextTokens = usage.EstimatedTotalTokens ?? -1;
                                break;

                            case AgentEvent.TextDelta delta:
                                if (wroteReasoning)
                                {
                                    // 推理块结束后补一个换行再接正文，避免首字粘在推理末尾。
                                    Output.Line();
                                    wroteReasoning = false;
                                }
                                assistantText.Append(delta.Text);
                                Output.Text(delta.Text);
                                break;

                            case AgentEvent.ReasoningDelta reasoningDelta:
                                if (showReasoning)
                                {
                                    // 不换行流式写出：原先调 Output.Muted 会给每个 delta 塞一个换行。
                                    Output.MutedText(reasoningDelta.Text);
                                    wroteReasoning = true;
                                }
                                break;

                            case AgentEvent.ToolCallRequested call:
                                if (deferToolLines) continue;

                                Output.Line();
                                Output.Line($"  → 调用 {call.ToolId} {Truncate(call.Arguments.GetRawText())}");
                                break;

                            case AgentEvent.ToolCallCompleted done:
                                if (deferToolLines)
                                {
                                    deferredTools.Add((done.Result.ToolId, done.Result));
                                    continue;
                                }

                                Output.Line($"  ← {done.Result.Outcome}" +
                                    (done.Result.Diagnostic is { } d ? $"（{d}）" : string.Empty));
                                break;

                            case AgentEvent.ContextCompacted compacted:
                                Output.Line();
                                Output.Line(compacted.Applied
                                    ? $"  ⇄ 已压缩 {compacted.RemovedMessages} 条历史"
                                      + $"（估算 {compacted.EstimatedTokensBefore} → {compacted.EstimatedTokensAfter} tokens）"
                                    : $"  ⇄ 未压缩：{compacted.Diagnostic}");
                                break;

                            case AgentEvent.RetryScheduled retry:
                                Output.Line();
                                Output.Line(
                                    $"  ↻ 请求失败（{retry.Reason}），"
                                    + $"{retry.DelayMilliseconds / 1000.0:0.#} 秒后重试"
                                    + $"（{retry.Attempt}/{retry.MaxAttempts}）");
                                break;

                            case AgentEvent.RunFinished finished:
                                Output.Line();
                                if (finished.Outcome != AgentRunOutcome.Completed)
                                    Output.Diagnostics($"  [结束：{finished.Outcome}] {finished.Diagnostic}");
                                break;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    Output.Line();
                    Output.Diagnostics("  [已取消]");
                }

                await activity.FinishTurnAsync();

                if (deferToolLines)
                    Output.PrintToolSummary(deferredTools, turnStartedAt.Elapsed);

                // 先追加用户输入、再追加助手回复，保持与对话及持久化日志一致的时序。
                // 旧版顺序写反（先 Assistant 后 User），导致第 2 轮起传给模型的历史顺序错乱。
                messages.Add(new AgentMessage(AgentRole.User, input));
                if (assistantText.Length > 0)
                    messages.Add(new AgentMessage(AgentRole.Assistant, assistantText.ToString()));
                Output.Line();
            }
        }
        finally
        {
            Console.CancelKeyPress -= onCancelKey;
            winch?.Dispose();
            abortCts?.Dispose();
            Output.Activity = null;
            Output.LiveRegion = null;

            foreach (var registry in mcpRegistries) registry.Dispose();
            foreach (var mcpClient in mcpClients) await mcpClient.DisposeAsync();
            if (kernelHost is not null) await kernelHost.DisposeAsync();
            composition.Dispose();

            Output.FinishForExit();
        }

        return 0;
    }

    private static (int Width, int Height)? TryReadConsoleSize()
    {
        try
        {
            if (Console.IsOutputRedirected) return null;
            var width = Console.WindowWidth;
            var height = Console.WindowHeight;
            return width > 0 ? (width, height) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>汇总启动面板要显示的运行时事实。</summary>
    private static StartupSummary BuildStartupSummary(
        ChatProviderConfig config,
        SessionComposition composition,
        string workspace,
        string sessionId,
        IToolDispatcher? dispatcher)
    {
        var tools = dispatcher?.Tools
            .Select(t => t.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList() ?? [];

        var mcp = composition.McpServers
            .Select(spec =>
            {
                var outcome = composition.McpOutcomes.GetValueOrDefault(spec.Name);
                return new McpServerStatus(
                    spec.Name,
                    spec.IsHttp ? "http" : "stdio",
                    outcome?.Connected ?? false,
                    outcome?.ToolCount ?? 0,
                    outcome?.Error);
            })
            .ToList();

        var catalog = composition.SkillCatalog;
        var skills = catalog?.Skills ?? [];

        var groups = skills
            .GroupBy(s => s.Source, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new SkillSourceGroup(
                g.Key,
                g.Select(s => s.Name).OrderBy(n => n, StringComparer.Ordinal).ToList()))
            .ToList();

        return new StartupSummary(
            ProductInfo.Version,
            config.Model,
            config.Name,
            workspace,
            sessionId,
            tools,
            mcp,
            skills.Count,
            groups)
        {
            ToolsKnown = dispatcher is not null,
        };
    }

    /// <summary>打印用法。</summary>
    private static void PrintHelp()
    {
        Output.Line($"dougong {ProductInfo.Version} —— .NET Agent Harness 参考宿主");
        Output.Line();
        Output.Line("用法：");
        Output.Line("  dougong                           启动对话（需要 provider 配置）");
        Output.Line("  dougong model                     选择 provider 与模型，写回配置文件");
        Output.Line("  dougong harness --help            Auto Harness 状态、诊断、工单、审阅激活与回滚");
        Output.Line("  dougong --doctor                  启动自检：逐项检查环境并给出下一步");
        Output.Line("  dougong --report                  输出诊断信息包（不含密钥与对话内容）");
        Output.Line("  dougong --version                 显示版本");
        Output.Line("  dougong --help                    显示本帮助");
        Output.Line("  dougong --acp                     以 ACP Agent 模式运行（stdout 归协议）");
        Output.Line("  dougong --list                    列出会话（带标题）");
        Output.Line("  dougong --search <关键词>         在会话历史里搜索");
        Output.Line("  dougong --changes <会话>          列出每轮改了哪些文件");
        Output.Line("  dougong --outline <会话>          列出每轮说了什么（轮次大纲）");
        Output.Line("  dougong --resume <会话>           恢复会话");
        Output.Line("  dougong --branch <会话> [--at N]  从第 N 条记录分叉（默认最后一条）");
        Output.Line();
        Output.Line("这几个不调用模型：密钥过期时也能用来找回会话。");
        Output.Line();
        Output.Line("第一次用：先跑 dougong --doctor 确认环境。");
        Output.Line();
        Output.Line("默认关闭的能力：");
        Output.Line("  DOUGONG_WEB_FETCH=1          允许模型抓取网页（默认关：会主动向外发请求）");
        Output.Line("  DOUGONG_TIME_CONTEXT=0       关闭时间上下文（默认开）");
        Output.Line("  DOUGONG_SPILL=0              关闭大结果落盘（默认开）");
        Output.Line();
        Output.Line($"provider 配置（推荐写 {ProviderConfigFile.DefaultPath}）：");
        Output.Line("  default_provider = \"deepseek\"");
        Output.Line("  [providers.deepseek]");
        Output.Line("  base_url = \"https://api.deepseek.com\"");
        Output.Line("  model    = \"deepseek-chat\"");
        Output.Line("  key_env  = \"DEEPSEEK_API_KEY\"   # 变量名，不是密钥本身");
        Output.Line();
        Output.Line("  密钥优先读本机凭据（dougong model 保存），也支持环境变量：export DEEPSEEK_API_KEY='...'");
        Output.Line("  环境变量优先于配置文件。会话内 /model 可切换 provider。");
        Output.Line();
        Output.Line("也可全用环境变量（优先级最高）：");
        Output.Line("  DOUGONG_PROVIDER_BASE    服务地址，如 https://api.deepseek.com");
        Output.Line("  DOUGONG_PROVIDER_MODEL   模型名");
        Output.Line("  DOUGONG_PROVIDER_KEY     密钥");
        Output.Line();
        Output.Line("可选：");
        Output.Line("  DOUGONG_PROVIDER_PROTOCOL  openai（默认）/ anthropic / responses");
        Output.Line("  DOUGONG_WORKSPACE          工作区目录，默认当前目录");
        Output.Line("  DOUGONG_HOME               用户数据根目录，默认 ~/.dougong");
        Output.Line("  DOUGONG_SHELL=1            启用 shell 工具（默认关闭）");
        Output.Line("  DOUGONG_MEMORY=1           启用 L1 偏好记忆（默认关闭）");
        Output.Line("  DOUGONG_CONTEXT_WINDOW     上下文窗口，设置后启用历史压缩");
        Output.Line("  DOUGONG_COMPACT_TRIGGER_RATIO  压缩触发比例（默认 0.75）");
        Output.Line("  DOUGONG_COMPACT_RETAIN_RATIO   压缩后保留比例（默认 0.16，须小于触发比例）");
        Output.Line("  DOUGONG_TUI=0              关闭底部活动行（默认在真终端里开启）");
        Output.Line("  DOUGONG_LOG=debug          分级日志：error/warn/info/debug");
        Output.Line();
        Output.Line("对话中可用：/help  /status  /exit  /usage  /where  /memory  /model  /plan  /permission");
        Output.Line();
        Output.Line("文档：https://github.com/zhanghaojie513/Dougong");
    }

    private static string? FindArg(string[] args, string name)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith(name + "=", StringComparison.Ordinal))
                return args[i][(name.Length + 1)..];
            if (args[i] == name && i + 1 < args.Length) return args[i + 1];
        }

        return null;
    }

    /// <summary>无值开关的完整集合。**参数解析与帮助检查共用这一份。**</summary>
    internal static readonly string[] SwitchArguments =
    [
        "--acp", "--version", "-v", "--help", "-h", "--doctor", "--report", "--list",
    ];

    /// <summary>带值开关：后面那个参数是它的值，不是独立参数。</summary>
    internal static readonly string[] ValuedArguments =
        ["--resume", "--branch", "--at", "--search", "--changes", "--outline"];

    private static string? FindUnknownArgument(string[] args)
    {
        var switches = SwitchArguments;
        var valued = ValuedArguments;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];

            if (valued.Any(v => arg.StartsWith(v + "=", StringComparison.Ordinal)))
                continue;

            if (Array.IndexOf(valued, arg) >= 0)
            {
                i++;
                continue;
            }

            if (Array.IndexOf(switches, arg) >= 0) continue;

            if (!arg.StartsWith('-')) return arg;

            return arg;
        }

        return null;
    }

    private static string Truncate(string text) =>
        text.Length <= 120 ? text : text[..120] + "…";
}
