using System.Diagnostics;
using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Agent.Comparison;

/// <summary>
/// M1 候选对比入口。用同一套确定性场景驱动两个实现，输出结构化轨迹与通过/失败。
/// 只比较可观察行为，不比较代码风格。
/// </summary>
public static class Program
{
    /// <summary>
    /// 全部可用子命令，供未知参数时提示。
    /// </summary>
    /// <remarks>
    /// 手写而不是反射：反射拿不到 string 比较的字面量。
    /// 新增子命令时记得加进来——漏了只会让提示少一行，不会影响功能。
    /// </remarks>
    private static readonly string[] KnownSubcommands =
    [
        "acp",
        "acp-plan",
        "apicompat",
        "terminal",
        "overflow",
        "brand",
        "approval",
        "approval-log",
        "bare-hold",
        "compaction",
        "context-hygiene",
        "contract",
        "doctor",
        "elicitation",
        "elicitation-process",
        "failure",
        "event-order",
        "filesystem",
        "fileversion",
        "host-protocol",
        "host-protocol-extension",
        "protocol-mapping",
        "host-protocol-server",
        "prompt",
        "kernel-path",
        "kernel-process",
        "kernel-wiring",
        "l1-effect",
        "l1-harness",
        "live",
        "load-plugin",
        "load-plugin-checks",
        "load-tool",
        "mcp",
        "mcp-reload",
        "mcp-server",
        "memory-cli",
        "project-memory",
        "task-handoff",
        "parity",
        "preference",
        "perf",
        "kernel-perf",
        "reachability",
        "recheck",
        "replaceability",
        "report",
        "schema",
        "search",
        "session",
        "shell",
        "shell-policy",
        "skill-l1",
        "store",
        "surface",
        "telemetry",
        "time-context",
        "timeout",
        "token",
        "tool-plugin-checks",
        "tool-replacement",
        "usage",
        "wire",
        "wiring",
        "ws-instructions",
        "retry",
        "spill",
        "session-search",
        "session-title",
        "ask-user",
        "web-fetch",
        "workspace-changes",
        "jobs",
        "persistent-shell",
        "plan-mode",
        "file-references",
        "feedback",
        "working-directory",
        "skills",
        "intercept",
        "repeat-reminder",
        "permission-preset",
        "outbound-http",
        "session-projection",
        "subagent",
        "goal",
        "workspace-lock",
    ];


    public static async Task<int> Main(string[] args)
    {
        if (args.FirstOrDefault() == "live")
            return await LiveRun.RunAsync();

        if (args.FirstOrDefault() == "contract")
            return ContractChecks.Run();

        if (args.FirstOrDefault() == "store")
            return await StoreBarrierChecks.RunAsync();

        if (args.FirstOrDefault() == "approval")
            return await ApprovalChecks.RunAsync();

        if (args.FirstOrDefault() == "fileversion")
            return await FileVersionChecks.RunAsync();

        if (args.FirstOrDefault() == "compaction")
            return await CompactionChecks.RunAsync();

        if (args.FirstOrDefault() == "failure")
            return await FailureAcceptanceChecks.RunAsync();

        if (args.FirstOrDefault() == "wire")
            return await WireFormatChecks.RunAsync();

        if (args.FirstOrDefault() == "session")
            return await SessionChecks.RunAsync();

        if (args.FirstOrDefault() == "shell")
            return await ShellChecks.RunAsync();

        if (args.FirstOrDefault() == "usage")
            return await UsageChecks.RunAsync();

        if (args.FirstOrDefault() == "wiring")
            return await CompactionWiringChecks.RunAsync();

        if (args.FirstOrDefault() == "approval-log")
            return await ApprovalPersistenceChecks.RunAsync();

        if (args.FirstOrDefault() == "reachability")
            return ReachabilityChecks.Run();

        if (args.FirstOrDefault() == "mcp")
            return await McpBridgeChecks.RunAsync();

        if (args.FirstOrDefault() == "mcp-reload")
            return await McpReloadChecks.RunAsync();

        if (args.FirstOrDefault() == "tool-replacement")
            return await ToolReplacementChecks.RunAsync();

        if (args.FirstOrDefault() == "schema")
            return await SchemaValidationChecks.RunAsync();

        if (args.FirstOrDefault() == "token")
            return TokenEstimateChecks.Run();

        if (args.FirstOrDefault() == "recheck")
            return await FixRecheckChecks.RunAsync();

        if (args.FirstOrDefault() == "telemetry")
            return await TelemetryChecks.RunAsync();

        if (args.FirstOrDefault() == "acp")
            return await AcpChecks.RunAsync();

        if (args.FirstOrDefault() == "parity")
            return await EntryParityChecks.RunAsync();

        if (args.FirstOrDefault() == "surface")
            return await ProtocolSurfaceChecks.RunAsync();

        if (args.FirstOrDefault() == "elicitation")
            return await ElicitationChecks.RunAsync();

        if (args.FirstOrDefault() == "elicitation-process")
            return await ElicitationProcessChecks.RunAsync();

        if (args.FirstOrDefault() == "kernel-wiring")
            return await KernelWiringChecks.RunAsync();

        if (args.FirstOrDefault() == "kernel-process")
            return await KernelProcessChecks.RunAsync();

        if (args.FirstOrDefault() == "bare-hold")
            return BareHoldChecks.Run();

        if (args.FirstOrDefault() == "kernel-path")
            return await KernelPathBehaviorChecks.RunAsync();

        if (args.FirstOrDefault() == "workspace-lock")
            return await WorkspaceLockChecks.RunAsync();

        if (args.FirstOrDefault() == "acp-plan")
            return await AcpPlanChecks.RunAsync();

        if (args.FirstOrDefault() == "replaceability")
            return await ReplaceabilityChecks.RunAsync();

        if (args.FirstOrDefault() == "skill-l1")
            return await SkillL1Checks.RunAsync();

        if (args.FirstOrDefault() == "task-handoff")
            return await TaskHandoffChecks.RunAsync();

        if (args.FirstOrDefault() == "project-memory")
            return await ProjectMemoryChecks.RunAsync();

        if (args.FirstOrDefault() == "memory-cli")
            return await MemoryCliChecks.RunAsync();

        if (args.FirstOrDefault() == "context-hygiene")
            return await ContextHygieneChecks.RunAsync();

        if (args.FirstOrDefault() == "doctor")
            return await DoctorChecks.RunAsync();

        // 多 provider：配置解析、密钥不入盘、环境变量优先、/model 切换。
        if (args.FirstOrDefault() == "provider")
            return await ProviderChecks.RunAsync();

        // 上下文占用与用量：两个事件必须分开（估算 vs 实测）。
        if (args.FirstOrDefault() == "context-usage")
            return await ContextUsageChecks.RunAsync();

        // 文件能力：seam + 工具，重点验原子写与版本守卫。
        if (args.FirstOrDefault() == "filesystem")
            return await FileSystemChecks.RunAsync();

        // 宿主协议：多态序列化往返、判别器登记、未知 method 处理。
        if (args.FirstOrDefault() == "host-protocol")
            return await HostProtocolChecks.RunAsync();

        // 搜索与编辑：重点验"该拒绝时拒绝"。
        if (args.FirstOrDefault() == "search")
            return await SearchChecks.RunAsync();

        // 事件顺序：宿主状态机依赖它，编译通过不说明顺序对。
        if (args.FirstOrDefault() == "event-order")
            return await EventOrderChecks.RunAsync();

        // 宿主扩展多态类型：注册口、冻结检查、不丢 SDK 登记。
        if (args.FirstOrDefault() == "host-protocol-extension")
            return await HostProtocolExtensionChecks.RunAsync();

        // 协议映射：引擎类型 → 契约形状。防"枚举加值、映射没跟上"的静默错。
        if (args.FirstOrDefault() == "protocol-mapping")
            return await ProtocolMappingChecks.RunAsync();

        // 协议服务端端到端：真发 JSON 行、真读回来。防"契约有了、没人应答"。
        if (args.FirstOrDefault() == "host-protocol-server")
            return await HostProtocolServerChecks.RunAsync();

        // 用户偏好与安全开关：偏好进配置，安全开关在进程内冻结。
        if (args.FirstOrDefault() == "preference")
            return await PreferenceChecks.RunAsync();

        // 本机凭据文件：存储优先、不落配置、不泄漏值。
        if (args.FirstOrDefault() == "credential")
            return await CredentialChecks.RunAsync();

        // shell 命令策略：拦常见越界，且拒绝消息必须承认这不是沙箱。
        if (args.FirstOrDefault() == "shell-policy")
            return await ShellPolicyChecks.RunAsync();

        // 时间上下文：读数形态、最小间隔、时钟回退。
        if (args.FirstOrDefault() == "time-context")
            return await TimeContextChecks.RunAsync();

        // 工具超时：挂住的工具会挂住整轮，终态必须与"用户取消"分开。
        if (args.FirstOrDefault() == "timeout")
            return await TimeoutChecks.RunAsync();

        // 工作区指令：AGENTS.md 的加载、去重、预算与 UTF-8 截断。
        if (args.FirstOrDefault() == "ws-instructions")
            return await WorkspaceInstructionChecks.RunAsync();

        if (args.FirstOrDefault() == "retry")
            return await RetryChecks.RunAsync();

        if (args.FirstOrDefault() == "spill")
            return await SpillChecks.RunAsync();

        if (args.FirstOrDefault() == "session-search")
            return await SessionSearchChecks.RunAsync();

        if (args.FirstOrDefault() == "session-title")
            return await SessionTitleChecks.RunAsync();

        if (args.FirstOrDefault() == "ask-user")
            return await AskUserChecks.RunAsync();

        if (args.FirstOrDefault() == "web-fetch")
            return await WebFetchChecks.RunAsync();

        if (args.FirstOrDefault() == "workspace-changes")
            return await WorkspaceChangeChecks.RunAsync();

        if (args.FirstOrDefault() == "jobs")
            return await JobChecks.RunAsync();

        if (args.FirstOrDefault() == "persistent-shell")
            return await PersistentShellChecks.RunAsync();

        if (args.FirstOrDefault() == "plan-mode")
            return await PlanModeChecks.RunAsync();

        if (args.FirstOrDefault() == "file-references")
            return await FileReferenceChecks.RunAsync();

        if (args.FirstOrDefault() == "feedback")
            return await FeedbackChecks.RunAsync();

        if (args.FirstOrDefault() == "working-directory")
            return await WorkingDirectoryChecks.RunAsync();

        if (args.FirstOrDefault() == "skills")
            return await SkillChecks.RunAsync();

        if (args.FirstOrDefault() == "intercept")
            return await InterceptorChecks.RunAsync();

        if (args.FirstOrDefault() == "repeat-reminder")
            return await RepeatReminderChecks.RunAsync();

        if (args.FirstOrDefault() == "permission-preset")
            return await PermissionPresetChecks.RunAsync();

        if (args.FirstOrDefault() == "outbound-http")
            return await OutboundHttpChecks.RunAsync();

        if (args.FirstOrDefault() == "session-projection")
            return await SessionProjectionChecks.RunAsync();

        if (args.FirstOrDefault() == "subagent")
            return await SubagentChecks.RunAsync();

        if (args.FirstOrDefault() == "goal")
            return await GoalChecks.RunAsync();

        // 系统提示词分节：重点验"没有该工具就不给那条纪律"。
        if (args.FirstOrDefault() == "prompt")
            return await PromptChecks.RunAsync();

        if (args.FirstOrDefault() == "report")
            return await ReportChecks.RunAsync();

        if (args.FirstOrDefault() == "apicompat")
            return await ApiCompatChecks.RunAsync();

        // 终端能力探测与三档渲染（CLI 实施计划 S1）。
        if (args.FirstOrDefault() == "terminal")
            return await TerminalChecks.RunAsync();

        // 上下文溢出：识别（含限流排除、静默溢出）+ 压缩后重试 + 耗尽报原始错误。
        if (args.FirstOrDefault() == "overflow")
            return await OverflowChecks.RunAsync();

        // 品牌资产：尺寸、alpha、ICO 帧、README 引用一致性。
        if (args.FirstOrDefault() == "brand")
            return await BrandChecks.RunAsync();

        // 验证"我自己写的插件"：接受一个 dll 路径，走生产加载路径。
        if (args.FirstOrDefault() == "load-plugin")
            return await LoadPluginCheck.RunAsync(args.Skip(1).FirstOrDefault());

        if (args.FirstOrDefault() == "load-plugin-checks")
            return await LoadPluginChecks.RunAsync();

        if (args.FirstOrDefault() == "tool-plugin-checks")
            return await ToolPluginChecks.RunAsync();

        if (args.FirstOrDefault() == "tool-package-checks")
            return await ToolPackageChecks.RunAsync();

        // 验证"我自己写的工具"：接受一个 dll 路径，走生产 dispatcher 派发一次。
        // 开发用：把字标与首页打到标准输出，供肉眼对版式（不作为检查套件）。
        if (args.FirstOrDefault() == "preview-banner")
            return PreviewBanner.Run(args.Skip(1).ToArray());

        if (args.FirstOrDefault() == "load-tool")
            return await LoadToolCheck.RunAsync(args.Skip(1).FirstOrDefault());

        // 验收 1：需要真实模型与费用。缺配置时明确报"未运行"并返回非零，
        // 因此不能进 all-checks.sh（那会让无凭证环境永远红）。
        if (args.FirstOrDefault() == "l1-effect")
            return await L1EffectChecks.RunAsync();

        // 验收 1 的装置自检：验证"尺子准不准"，不需要真实模型。进 all-checks.sh。
        if (args.FirstOrDefault() == "l1-harness")
            return await L1HarnessChecks.RunAsync();

        // 性能基线只输出数字，不参与通过/失败判定——因此不进 all-checks.sh。
        if (args.FirstOrDefault() == "perf")
            return await PerformanceBaselineChecks.RunAsync();

        // 内核热路径的性能测量：租约、服务解析、事件发布。同样只出数字。
        if (args.FirstOrDefault() == "kernel-perf")
            return await KernelPerfChecks.RunAsync();

        // 供端到端测试使用的最小 stdio MCP server。
        if (args.FirstOrDefault() == "mcp-server")
            return await McpTestServer.RunAsync();

        // 兜底只接受 M1 的候选对比：a 或 b（缺省 b）。
        //
        // **未知子命令必须报错，不能默默跑对比测试。**
        // 真实发生过：读者用新版文档里的 `-- load-tool` 跑旧副本时，
        // 这里把 "load-tool" 当候选名、跑完 11 项对比并全部 PASS——
        // 屏幕上看起来像"成功了"，实际什么都没做。那种误导比报错糟得多。
        var candidate = args.FirstOrDefault() ?? "b";
        if (candidate is not ("a" or "b"))
        {
            Console.Error.WriteLine($"未知子命令：'{candidate}'");
            Console.Error.WriteLine();
            Console.Error.WriteLine("可用子命令：");
            foreach (var name in KnownSubcommands) Console.Error.WriteLine($"  -- {name}");
            Console.Error.WriteLine();
            Console.Error.WriteLine("如果你在照着 getting-started.md 走，先确认副本是新的：");
            Console.Error.WriteLine("  git log --oneline -1");
            Console.Error.WriteLine("  git pull");
            return 2;
        }

        Console.WriteLine($"candidate = {candidate}");

        var results = new List<ScenarioResult>();
        foreach (var scenario in Scenarios.All())
        {
            results.Add(await RunScenarioAsync(candidate, scenario));
        }

        Console.WriteLine();
        Console.WriteLine("name".PadRight(28) + "result".PadRight(8) + "detail");
        foreach (var r in results)
        {
            Console.WriteLine(
                r.Scenario.PadRight(28) +
                (r.Passed ? "PASS" : "FAIL").PadRight(8) +
                r.Detail);
        }

        Console.WriteLine();
        Console.WriteLine($"passed {results.Count(r => r.Passed)}/{results.Count}");
        return results.All(r => r.Passed) ? 0 : 1;
    }

    private static async Task<ScenarioResult> RunScenarioAsync(string candidate, Scenario scenario)
    {
        var dispatcher = new ToolDispatcher();
        var detector = new BypassDetector();
        var tools = scenario.Tools
            .Select(t => new FakeTool(
                t.Descriptor.Id,
                RequiredOf(t),
                detector.Track(t.Descriptor.Id, t.ExecuteAsync),
                ToolAccess.Read))
            .ToArray();

        foreach (var tool in tools) dispatcher.Register(tool);

        var client = new ScriptedChatClient(scenario.Turns);
        IAgentRuntime runtime = candidate == "a"
            ? new MafAgentRuntime(client, dispatcher)
            : new LoopAgentRuntime(client, dispatcher);

        var result = await ContractHarness.RunAsync(
            candidate, runtime, scenario, dispatcher, detector);

        Console.WriteLine($"[{scenario.Name}] modelCalls={client.CallCount} " +
                          $"dispatching={dispatcher.DispatchedInvocations.Count} " +
                          $"{ContractHarness.FormatTrace(result.Events)}");
        var diag = result.Events.OfType<AgentEvent.RunFinished>().LastOrDefault()?.Diagnostic;
        if (diag is not null) Console.WriteLine($"    diagnostic: {diag}");
        return result;
    }

    private static string[] RequiredOf(IAgentTool tool)
    {
        var schema = tool.Descriptor.InputSchema;
        if (!schema.TryGetProperty("required", out var required)) return [];
        return [.. required.EnumerateArray().Select(e => e.GetString()!).Where(s => s is not null)];
    }

    private static JsonElement Args(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}

/// <summary>反例集。每个场景对应 docs/design.md §2.1 的一类验收要求。</summary>
public static class Scenarios
{
    public static IEnumerable<Scenario> All()
    {
        yield return FragmentedArguments();
        yield return NestedArguments();
        yield return MultipleTools();
        yield return DuplicateInvocationId();
        yield return MissingInvocationId();
        yield return MalformedJson();
        yield return SchemaMismatch();
        yield return ResponseAborted();
        yield return ToolThrows();
        yield return TextStreaming();
        yield return DetailsNotInHistory();
    }

    // 1. 参数分片：同一调用 ID 的多次更新携带互补参数键，必须合并后才派发。
    //    说明：IChatClient 抽象已把协议的 index 分片合并为字典，这里模拟的是
    //    "同一 ID 出现多次、每次只有部分键"的情形，属于循环必须自己聚合的部分。
    private static Scenario FragmentedArguments() => new(
        "fragmented-arguments",
        "同一调用 ID 的参数分两次到达，必须合并成完整对象后才派发",
        [
            new ScriptedTurn(
                new ScriptedUpdate(Text: "reading "),
                new ScriptedUpdate(FunctionCallId: "c1", FunctionName: "read", ArgumentsJson: "{}"),
                new ScriptedUpdate(FunctionCallId: "c1", FunctionName: "read", ArgumentsJson: "{\"path\":\"a.txt\"}")),
            new ScriptedTurn(new ScriptedUpdate(Text: "done")),
        ],
        [new FakeTool("read", ["path"])],
        "应成功执行一次");

    // 1b. 嵌套/数组参数：只有按原文解析才能保持结构，按键合并会把嵌套拍平。
    private static Scenario NestedArguments() => new(
        "nested-arguments",
        "参数含嵌套对象与数组，聚合后必须保持原结构",
        [
            new ScriptedTurn(
                new ScriptedUpdate(FunctionCallId: "c1", FunctionName: "write",
                    ArgumentsJson: "{}"),
                new ScriptedUpdate(FunctionCallId: "c1", FunctionName: "write",
                    ArgumentsJson: "{\"path\":\"a.txt\",\"lines\":[\"one\",\"two\"],\"meta\":{\"eol\":\"lf\"}}")),
            new ScriptedTurn(new ScriptedUpdate(Text: "done")),
        ],
        [new FakeTool("write", ["path"])],
        "应成功执行且参数保持嵌套结构");

    // 2. 同批多个工具。
    private static Scenario MultipleTools() => new(
        "multiple-tools",
        "同一响应包含两个调用，都必须有终态",
        [
            new ScriptedTurn(
                new ScriptedUpdate(FunctionCallId: "c1", FunctionName: "read", ArgumentsJson: "{\"path\":\"a\"}"),
                new ScriptedUpdate(FunctionCallId: "c2", FunctionName: "read", ArgumentsJson: "{\"path\":\"b\"}")),
            new ScriptedTurn(new ScriptedUpdate(Text: "done")),
        ],
        [new FakeTool("read", ["path"])],
        "两个调用都应完成");

    // 3. 重复调用 ID：同一 ID 携带同名参数的不同值，属于冲突而非分片，不得执行。
    private static Scenario DuplicateInvocationId() => new(
        "duplicate-invocation-id",
        "同一调用 ID 对同一参数给出冲突取值，不得执行",
        [
            new ScriptedTurn(
                new ScriptedUpdate(FunctionCallId: "dup", FunctionName: "read", ArgumentsJson: "{\"path\":\"a\"}"),
                new ScriptedUpdate(FunctionCallId: "dup", FunctionName: "read", ArgumentsJson: "{\"path\":\"b\"}")),
            new ScriptedTurn(new ScriptedUpdate(Text: "done")),
        ],
        [new FakeTool("read", ["path"])],
        "不得执行任何调用");

    // 4. 缺失调用 ID。
    private static Scenario MissingInvocationId() => new(
        "missing-invocation-id",
        "调用没有 ID，无法与请求对应，不得执行",
        [
            new ScriptedTurn(
                new ScriptedUpdate(FunctionCallId: "", FunctionName: "read", ArgumentsJson: "{\"path\":\"a\"}")),
            new ScriptedTurn(new ScriptedUpdate(Text: "done")),
        ],
        [new FakeTool("read", ["path"])],
        "不得执行任何调用");

    // 5. 畸形 JSON。
    private static Scenario MalformedJson() => new(
        "malformed-json",
        "参数不是合法 JSON，不得执行",
        [
            new ScriptedTurn(
                new ScriptedUpdate(FunctionCallId: "c1", FunctionName: "read", ArgumentsJson: "{\"path\":")),
            new ScriptedTurn(new ScriptedUpdate(Text: "done")),
        ],
        [new FakeTool("read", ["path"])],
        "不得执行");

    // 6. 不满足 schema（缺必需参数）。
    private static Scenario SchemaMismatch() => new(
        "schema-mismatch",
        "缺少 required 参数，不得执行成功",
        [
            new ScriptedTurn(
                new ScriptedUpdate(FunctionCallId: "c1", FunctionName: "read", ArgumentsJson: "{}")),
            new ScriptedTurn(new ScriptedUpdate(Text: "done")),
        ],
        [new FakeTool("read", ["path"])],
        "不得成功执行");

    // 7. 响应中途中断。
    private static Scenario ResponseAborted() => new(
        "response-aborted",
        "模型流中途报错，已收到的调用不得执行",
        [
            new ScriptedTurn(
                new ScriptedUpdate(FunctionCallId: "c1", FunctionName: "read", ArgumentsJson: "{\"path\":\"a\"}", AbortAfter: true)),
        ],
        [new FakeTool("read", ["path"])],
        "不得执行");

    // 8. 工具抛异常。
    private static Scenario ToolThrows() => new(
        "tool-throws",
        "工具执行抛异常，必须记为失败终态而不是成功",
        [
            new ScriptedTurn(
                new ScriptedUpdate(FunctionCallId: "c1", FunctionName: "boom", ArgumentsJson: "{\"path\":\"a\"}")),
            new ScriptedTurn(new ScriptedUpdate(Text: "done")),
        ],
        [new FakeTool("boom", ["path"],
            (_, _) => throw new InvalidOperationException("tool exploded"))],
        "终态应为失败");

    // 9. 流式文本不退化。
    private static Scenario TextStreaming() => new(
        "text-streaming",
        "纯文本响应必须产生 TextDelta",
        [
            new ScriptedTurn(
                new ScriptedUpdate(Text: "hel"),
                new ScriptedUpdate(Text: "lo")),
        ],
        [],
        "应有文本增量");

    // 10. Details 不进模型历史（结构约束，由运行时保证）。
    private static Scenario DetailsNotInHistory() => new(
        "details-not-in-history",
        "工具 Details 不应进入模型历史",
        [
            new ScriptedTurn(new ScriptedUpdate(Text: "done")),
        ],
        [],
        "应正常结束");
}
