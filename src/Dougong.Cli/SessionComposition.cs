using Dougong.Acp;
using Dougong.Agent;
using Dougong.Hosting;
using Dougong.Ai;
using Dougong.Mcp;
using Microsoft.Extensions.AI;

namespace Dougong.Cli;

/// <summary>
/// 会话装配：把「一个会话需要哪些零件」集中在一处。
/// </summary>
/// <remarks>
/// 存在的理由是一个真实缺口：REPL 与 ACP 曾各自写一套装配，结果 ACP 模式
/// 只注册了 read_file/write_file，MCP 工具、shell、上下文压缩、用量记账全都没接，
/// 而 REPL 全都有。同一份 SDK 从两个入口暴露出的能力不一致。
/// <para>
/// 治法是让两个入口都调用这里，而不是各自维护一份清单——否则下次加能力还会漏掉一边。
/// </para>
/// </remarks>
public sealed class SessionComposition : IDisposable
{
    private readonly string _workspace;
    private readonly string _sessionId;
    private readonly IChatClient _client;
    private readonly Dougong.Evolution.HarnessLiveCapture? _liveHarnessCapture;
    private readonly int? _explicitOutputTokens;
    private readonly IToolApprover _approver;
    private readonly bool _shellEnabled;
    // 作业注册表要随会话释放：留着会让子进程变成孤儿。
    private JobRegistry? _jobRegistry;
    private PersistentShell? _persistentShell;

    /// <summary>计划模式状态。**会话级**：用户开关一次，跨轮保持。</summary>
    private readonly PlanMode _planMode = new();

    /// <summary>
    /// 权限预设：当前审批策略与可选档位。
    /// </summary>
    /// <remarks>
    /// <b>会话级</b>：用户切一次，跨轮保持。它不落盘——重开会话回到默认档，
    /// 那是安全的缺省（不会因为上次选了"无人值守"而这次悄悄不问了）。
    /// </remarks>
    public PermissionPresets Permissions { get; }

    /// <summary>
    /// 会话的有效工作目录。**会话级**：换过之后跨轮保持。
    /// </summary>
    /// <remarks>
    /// <b>为什么放在装配层而不是工具里</b>：文件系统、shell、运行时注入
    /// 三处都要它，而工具只是写入方之一（宿主也可以换）。
    /// 放在工具里会让"用户在界面上换目录"必须伪造一次工具调用。
    /// </remarks>
    private readonly WorkingDirectory _directory;

    /// <summary>目录变更的持久化；null 表示不持久化（无会话文件时）。</summary>
    private readonly IWorkingDirectoryStore? _directoryStore;

    /// <summary>文件能力的本地实现。<see cref="WorkingDirectoryTool"/> 换目录时要同步它。</summary>
    private LocalFileSystem? _files;

    /// <summary>shell 执行器。<see cref="WorkingDirectoryTool"/> 换目录时要同步它。</summary>
    private LocalShellExecutor? _shellExecutor;

    /// <summary>
    /// 技能发现来源。
    /// </summary>
    /// <remarks>
    /// <b>按原始项目扫，不按当前有效目录</b>：换目录是为了"在某处干活"，
    /// 而技能是这个项目/这个用户的约定。若跟着换，模型从子目录切回根目录时
    /// 技能列表会变——而它已经加载过的正文不会变，那是不一致。
    /// </remarks>
    private readonly SkillDiscovery? _skills;

    /// <summary>
    /// 重复调用检测。
    /// </summary>
    /// <remarks>
    /// <b>会话级单实例</b>：链要跨迭代保持，所以不能每次装配一个新对象。
    /// 它在每轮开始时自行清零（见 <c>RepeatToolReminder.Reset</c>）。
    /// </remarks>
    private readonly RepeatToolReminder? _repeatDetection = new();

    /// <summary>
    /// 子 agent 注册表（含深度与并发上限）。
    /// </summary>
    /// <remarks>
    /// <b>会话级单实例</b>：活跃子 agent 的生命周期归它管，释放时要等它们退出。
    /// </remarks>
    private readonly SubagentRegistry _subagents = new();

    /// <summary>
    /// 会话目标。**会话级**：跨轮保持，与 plan mode 同级。
    /// </summary>
    private readonly SessionGoal _goal = new();

    /// <summary>当前委派深度；主对话为 0。</summary>
    private readonly int _delegationDepth;

    /// <summary>提问传输。默认走终端；ACP 路径注入自己的实现。</summary>
    private readonly IAskUserHost _askUserHost;

    /// <summary>计划模式（供 REPL 的 <c>/plan</c> 命令切换）。</summary>
    public PlanMode PlanMode => _planMode;
    private readonly int _contextWindow;
    private readonly int _requestOutputReserve;

    /// <summary>
    /// 推理强度档位；null 表示不发送。见 <see cref="ChatProviderConfig.ReasoningEffort"/>。
    /// </summary>
    private readonly string? _reasoningEffort;
    private readonly IReadOnlyList<McpServerSpec> _mcpServers;

    private SessionComposition(
        string sessionId,
        string workspace,
        IChatClient client,
        IToolApprover approver,
        bool shellEnabled,
        int contextWindow,
        int requestOutputReserve,
        IReadOnlyList<McpServerSpec> mcpServers,
        IMemoryInjector? memory = null,
        MemoryStore? memoryStore = null,
        IAskUserHost? askUserHost = null,
        string? restoredDirectory = null,
        IWorkingDirectoryStore? directoryStore = null,
        SkillDiscovery? skills = null,
        int delegationDepth = 0,
        SubagentRegistry? subagents = null,
        string? reasoningEffort = null)
    {
        _sessionId = sessionId;
        _liveHarnessCapture = LiveHarnessCaptureHost.Create(workspace, contextWindow, requestOutputReserve);
        _explicitOutputTokens = int.TryParse(Environment.GetEnvironmentVariable("DOUGONG_MAX_OUTPUT_TOKENS"), out var outputTokens) && outputTokens > 0 ? outputTokens : null;
        _workspace = workspace;
        _client = client;
        _approver = approver;
        _shellEnabled = shellEnabled;
        _contextWindow = contextWindow;
        _requestOutputReserve = requestOutputReserve;
        _reasoningEffort = reasoningEffort;
        _mcpServers = mcpServers;
        Memory = memory;
        MemoryStore = memoryStore;
        _directoryStore = directoryStore;
        _skills = skills;
        _delegationDepth = delegationDepth;
        if (subagents is not null) _subagents = subagents;

        // 默认档取决于入口能不能问人：控制台与 ACP 都有人答，
        // 自动批准模式下不问。**默认值在这里定，而不是让每个入口自己记着传**。
        Permissions = PermissionPresets.CreateDefault(
            approver is AutoApproveApprover
                ? ApprovalPolicy.Never
                : ApprovalPolicy.AskOnRisk);

        // **原始项目永远是构造时的工作区**，恢复的有效目录只影响相对路径起点。
        // 恢复的目录已不存在时退回原始项目——一个指向已删目录的会话
        // 会让每次相对路径操作都失败，而用户看不出原因。
        _directory = new WorkingDirectory(workspace, restoredDirectory);
        if (!_directory.TryEnsureExists(out _, out _))
        {
            // 原始项目也没了：保持构造值，让第一次工具调用给出明确错误
            // （"目录不存在"），而不是在装配期抛一个用户无法处置的异常。
        }

        // 默认走终端：REPL 是主入口，而"没有注入"不该让它不可用。
        _askUserHost = askUserHost ?? new ConsoleAskUserHost(null);
    }

    /// <summary>
    /// 从 <c>DOUGONG_COMPACT_TRIGGER_RATIO</c> 与 <c>DOUGONG_COMPACT_RETAIN_RATIO</c>
    /// 读取压缩比例覆盖。
    /// </summary>
    /// <remarks>
    /// <b>为什么需要这个入口</b>：这两个比例此前只有构造参数上的字面量，
    /// 没有任何调用点传值，也没有环境变量——用户完全被隐式默认（0.75 / 0.16）支配，
    /// 既看不到也改不了。压缩行为直接决定"会话能跑多长"和"多久花一次摘要调用"，
    /// 属于必须可见可调的配置。
    /// <para>
    /// <b>返回错误而不抛</b>：<c>--doctor</c> 要把非法配置报成一条失败项，
    /// 而装配期要硬失败。判据共享、控制流不同，与
    /// <see cref="ContextBudgetValidation"/> 的分工一致。
    /// </para>
    /// <para>
    /// 只覆盖比例，不覆盖头尾条数：那两个是结构约束（保证工具调用与结果不被拆开），
    /// 不是调参项。
    /// </para>
    /// </remarks>
    /// <param name="trigger">触发比例；未设置时为 <see cref="SlidingWindowCompactor.DefaultTriggerRatio"/>。</param>
    /// <param name="retain">保留比例；未设置时为 <see cref="SlidingWindowCompactor.DefaultRetainRatio"/>。</param>
    /// <param name="error">非法时的一句话说明；合法时为 null。</param>
    public static bool TryReadCompactionRatios(
        out double trigger, out double retain, out string? error)
    {
        trigger = SlidingWindowCompactor.DefaultTriggerRatio;
        retain = SlidingWindowCompactor.DefaultRetainRatio;
        error = null;

        if (!TryReadRatio("DOUGONG_COMPACT_TRIGGER_RATIO", ref trigger, out error)) return false;
        if (!TryReadRatio("DOUGONG_COMPACT_RETAIN_RATIO", ref retain, out error)) return false;

        // 保留必须严格小于触发，否则压缩后仍在阈值之上——每次调用都再压一次，
        // 摘要要花模型调用，表现为会话越来越慢、账单越来越高，且没有任何错误提示。
        if (retain >= trigger)
        {
            error = $"保留比例 {retain} 必须小于触发比例 {trigger}；"
                + "否则压缩后仍越过阈值，每次调用都会重复压缩。";
            return false;
        }

        return true;

        static bool TryReadRatio(string name, ref double value, out string? error)
        {
            error = null;
            var raw = Environment.GetEnvironmentVariable(name);

            // 没设 ≠ 设错。空字符串按未设置处理，与窗口变量的读法保持一致。
            if (string.IsNullOrWhiteSpace(raw)) return true;

            // 设了但不是 (0,1) 的数：必须报出来。静默回退到默认值最危险——
            // 用户以为自己调过了，而实际跑的是默认策略。
            if (!double.TryParse(raw, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsed)
                || parsed <= 0 || parsed >= 1)
            {
                error = $"{name}='{raw}' 不是 (0, 1) 之间的数";
                return false;
            }

            value = parsed;
            return true;
        }
    }

    /// <summary>
    /// 按偏好决定记忆目录（<c>[preferences] memory</c> 与 <c>memory_dir</c>）。
    /// </summary>
    /// <remarks>
    /// 默认**关闭**。这不是保守，是数据流决定的：启用记忆意味着
    /// 用户的历史偏好会被写进后续每一次 prompt，并且可能发给远端模型。
    /// `skills-evolution.md §4` 要求这条数据流"分别可观察、可禁用"，
    /// 因此它必须显式开启。
    /// <para>
    /// 取值：<c>1</c>/<c>true</c> 开启（用默认目录），或一个目录路径。
    /// </para>
    /// </remarks>
    /// <param name="sessionDirectory">会话目录，用于推出默认记忆目录。</param>
    /// <summary>
    /// 记忆目录；未启用记忆时返回 null。
    /// </summary>
    /// <remarks>
    /// <b>默认位置只有一处来源</b>：<see cref="DougongHome.MemoryDirectory"/>。
    /// <para>
    /// 此前默认位置是从调用方传进来的 <c>sessionDirectory</c> 用
    /// <c>Path.Combine(dir, "..", "memory")</c> 推出来的。而两个入口传的东西不同：
    /// REPL 传 <c>&lt;home&gt;/sessions</c>（推出 <c>&lt;home&gt;/memory</c>），
    /// ACP 传 <c>&lt;workspace&gt;/.dougong</c>（推出 <c>&lt;workspace&gt;/memory</c>）。
    /// 同一个功能落在两个位置，而两边都不报错——用户会看到"记忆时有时无"。
    /// </para>
    /// <para>
    /// 现在默认值只由 home 决定，参数不再参与路径推导。保留它是为了
    /// **不破坏已有调用点**（ACP 那边还要用它定位会话存储），
    /// 但记忆位置与它无关了。
    /// </para>
    /// </remarks>
    /// <param name="sessionDirectory">
    /// 会话目录。**不再用于推导记忆位置**——保留参数只为调用方兼容。
    /// </param>
    public static string? ResolveMemoryDirectory(string sessionDirectory)
    {
        _ = sessionDirectory;

        // 布尔来自冻结的偏好（环境变量可临时覆盖），路径只来自配置或 home。
        var switches = SecuritySwitches.Current;
        if (!switches.Memory) return null;

        // 配了 memory_dir 就用它（外置盘、同步目录）；否则用 home 下的默认位置。
        return !string.IsNullOrWhiteSpace(switches.MemoryDirectory)
            ? switches.MemoryDirectory
            : DougongHome.MemoryDirectory;
    }

    /// <summary>从环境变量读取共用配置，构造装配器（不启用记忆）。</summary>
    /// <remarks>
    /// 环境变量是当前两个入口唯一的共同配置来源。ACP 模式的审批器由协议实现，
    /// 因此作为参数传入；其余全部从环境读取。
    /// <para>
    /// 本重载不启用 L1 记忆。需要记忆时用 <see cref="CreateAsync"/>。
    /// 保留它是为了不破坏已有调用点与检查项——"加能力"不该顺手改掉旧签名。
    /// </para>
    /// </remarks>
    public static SessionComposition FromEnvironment(
        string sessionId, string workspace, IChatClient client, IToolApprover approver) =>
        Create(sessionId, workspace, client, approver, memory: null, memoryStore: null);

    /// <summary>
    /// 从环境变量读取共用配置，并按需启用 L1 记忆。
    /// </summary>
    /// <param name="sessionId">会话标识。</param>
    /// <param name="workspace">工作区绝对路径。</param>
    /// <param name="client">模型连接器。</param>
    /// <param name="approver">审批器。</param>
    /// <param name="memoryDirectory">
    /// 记忆文件目录；null 表示不启用记忆。启用与否由调用方按
    /// <c>DOUGONG_MEMORY</c> 决定，这里不读该变量——两个入口的默认值可能不同，
    /// 而"是否启用数据流"必须是显式决定，不能藏在第二个地方。
    /// </param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <param name="contextWindow">
    /// 上下文窗口；null 表示按环境变量与默认值决定。
    /// 由调用方从已解析的 provider 配置传入——**这是唯一能让配置文件里
    /// 的 context_window 真正生效的路径**：装配本身不持有 ChatProviderConfig，
    /// 它只认调用方给的数。
    /// </param>
    /// <param name="requestOutputReserve">
    /// 单次请求的输出预留；null 表示按环境变量与默认值决定。
    /// **注意是预留，不是模型容量上限**——两者的区别见
    /// <see cref="ContextLimits.RequestOutputReserve"/>。
    /// </param>
    /// <param name="sessionLogPath">
    /// 会话日志路径。**给了它才持久化工作目录**——目录变更要与会话绑定，
    /// 否则恢复会话后模型看到的目录和它上次以为的不一样，
    /// 而它会按错的目录继续拼相对路径。null 表示不持久化（如无文件场景）。
    /// </param>
    public static async Task<SessionComposition> CreateAsync(
        string sessionId, string workspace, IChatClient client, IToolApprover approver,
        string? memoryDirectory = null, CancellationToken cancellationToken = default,
        int? contextWindow = null, int? requestOutputReserve = null,
        string? sessionLogPath = null, string? reasoningEffort = null)
    {
        // 记忆按工作区分文件：跨工作区默认不传播（skills-evolution.md §3）。
        // 用路径哈希而不是文件名，避免不同工作区撞到同一个文件。
        IMemoryInjector? memory = null;
        MemoryStore? memoryStore = null;
        if (!string.IsNullOrWhiteSpace(memoryDirectory))
        {
            var key = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(workspace))))[..16];
            var path = Path.Combine(memoryDirectory, $"{key}.jsonl");
            memoryStore = await MemoryStore.OpenAsync(path, cancellationToken).ConfigureAwait(false);
            memory = new StoreMemoryInjector(memoryStore);
        }

        return Create(
            sessionId, workspace, client, approver, memory, memoryStore,
            contextWindow, requestOutputReserve, sessionLogPath, reasoningEffort);
    }

    private static SessionComposition Create(
        string sessionId, string workspace, IChatClient client, IToolApprover approver,
        IMemoryInjector? memory, MemoryStore? memoryStore,
        int? configuredContextWindow = null, int? configuredOutputReserve = null,
        string? sessionLogPath = null, string? reasoningEffort = null)
    {
        // 走冻结快照，不直接读环境变量：
        // 安全开关必须在进程启动时定下来，否则模型改了配置文件就能影响
        // 下一次读取（自举漏洞）。见 SecuritySwitches 的类型注释。
        var shellEnabled = SecuritySwitches.Current.Shell;

        // 取值优先级：调用方传入（来自 provider 配置）> 环境变量 > 默认。
        //
        // **顺序不能反**：配置文件是用户明确的持久选择，环境变量是临时覆盖。
        // 但这里让配置优先，因为 Claude Code 那条 `DOUGONG_CONTEXT_WINDOW`
        // 是给"没配置文件"的旧用法留的——两处都设时，文件里那个是他真正想要的。
        // 真正的临时覆盖用 DOUGONG_MAX_OUTPUT_TOKENS（见下面的审计说明）。
        var contextWindow = configuredContextWindow is > 0
            ? configuredContextWindow.Value
            : int.TryParse(
                Environment.GetEnvironmentVariable("DOUGONG_CONTEXT_WINDOW"), out var window)
                && window > 0
                ? window
                : 0;

        // 请求输出预留同理。**取值来源与模型容量上限无关**：
        // 模型容量（配置里的 max_output_tokens）只用于构造请求的 max_tokens，
        // 不参与压缩预算——那是 dsh 的 reservedCompletionTokens 角色。
        var outputReserve = configuredOutputReserve is > 0
            ? configuredOutputReserve.Value
            : EffectiveRequestOutputReserve();

        // 比例配置错要在装配时炸，不能带病启动：
        // 保留 ≥ 触发时压缩后仍在阈值之上，表现是每轮都压一次——
        // 会话越来越慢、账单越来越高，而界面上没有任何错误。
        if (!TryReadCompactionRatios(out var triggerRatio, out var retainRatio, out var error))
            throw new InvalidOperationException($"压缩比例配置无效：{error}");

        // 恢复已记录的目录。读不到（文件不存在）就是"从未换过"，按原始项目跑——
        // 那是正确的缺省，不是错误。
        IWorkingDirectoryStore? directoryStore = null;
        string? restoredDirectory = null;
        if (!string.IsNullOrWhiteSpace(sessionLogPath))
        {
            directoryStore = new JsonlWorkingDirectoryStore(
                JsonlWorkingDirectoryStore.PathFor(sessionLogPath));
            restoredDirectory = directoryStore.ReadLastAsync(CancellationToken.None)
                .GetAwaiter().GetResult()?.Cwd;
        }

        // 技能发现：项目级（原始项目）→ 用户级。
        // **用原始项目而不是有效目录**：技能是项目/用户的约定，
        // 不该因为模型 cd 到某个子目录就变。
        var skills = new SkillDiscovery(
        [
            new SkillRoot(100, "project-dsh", Path.Combine(workspace, ".dougong", "skills")),
            new SkillRoot(200, "project-agents", Path.Combine(workspace, ".agents", "skills")),
            // DougongHome.SkillsDirectory 已经是 <home>/skills，直接用它。
            new SkillRoot(400, "user-dsh", Dougong.Ai.DougongHome.SkillsDirectory),
        ]);

        return new SessionComposition(
            sessionId, workspace, client, approver,
            shellEnabled, contextWindow, outputReserve, ParseMcpServers(), memory, memoryStore,
            askUserHost: null, restoredDirectory, directoryStore, skills,
            reasoningEffort: reasoningEffort)
        {
            TriggerRatio = triggerRatio,
            RetainRatio = retainRatio,
        };
    }

    /// <summary>本次会话的压缩触发比例。</summary>
    public double TriggerRatio { get; private init; } = SlidingWindowCompactor.DefaultTriggerRatio;

    /// <summary>本次会话的压缩保留比例。</summary>
    public double RetainRatio { get; private init; } = SlidingWindowCompactor.DefaultRetainRatio;

    /// <summary>本次会话是否启用了 shell 工具。</summary>
    public bool ShellEnabled => _shellEnabled;

    /// <summary>
    /// 单次请求的输出预留。**装配与 <c>--doctor</c> 必须用同一个数**，
    /// 否则诊断报"配置可行"而实际跑起来不可行——那比不检查更糟。
    /// </summary>
    /// <remarks>
    /// <b>这是"我方准备让模型写多少"，不是"这个模型最多能吐多长"。</b>
    /// 后者（配置里的 <c>max_output_tokens</c>）可能是 1048576，与上下文窗口同大；
    /// 拿它算压缩预算会得出负数，装配期抛异常、应用起不来。
    /// <para>
    /// 4096 是保守值：绝大多数回复远短于此，而预留越小、可用历史越多。
    /// 需要更长回复时用 <c>DOUGONG_MAX_OUTPUT_TOKENS</c> 调，代价是压缩更早触发。
    /// </para>
    /// </remarks>
    public const int DefaultRequestOutputReserve = 4_096;

    /// <summary>本次会话的单次请求输出预留。</summary>
    public int RequestOutputReserve => _requestOutputReserve;

    /// <summary>
    /// 装配用的请求输出预留。**装配与 --doctor 必须取同一个值**，
    /// 否则诊断报配置可行而实际跑起来不可行——那比不检查更糟。
    /// </summary>
    public static int EffectiveRequestOutputReserve() =>
        int.TryParse(
            Environment.GetEnvironmentVariable("DOUGONG_REQUEST_OUTPUT_RESERVE"), out var value)
        && value > 0
            ? value
            : DefaultRequestOutputReserve;

    /// <summary>本次会话的上下文窗口；0 表示不压缩。</summary>
    public int ContextWindow => _contextWindow;

    /// <summary>本次会话的推理强度档位；null 表示未设置。</summary>
    public string? ReasoningEffort => _reasoningEffort;

    /// <summary>本次会话配置的 MCP server 列表。</summary>
    public IReadOnlyList<McpServerSpec> McpServers => _mcpServers;

    /// <summary>
    /// 每台 MCP server 的连接结局，按配置名索引。**调用过
    /// <see cref="ConnectMcpAsync"/> 之后才有内容**；没尝试过的名字不在里面。
    /// </summary>
    /// <remarks>
    /// <b>为什么用字典而不是写回 <see cref="McpServerSpec"/></b>：
    /// 那是 record（值语义），而 <c>_mcpServers</c> 是只读列表，
    /// 元素替换不掉。用一个旁挂的字典既保留"同一份配置"这个来源，
    /// 又能记录运行期结果——这就是<b>伴生数据</b>而不是改配置。
    /// </remarks>
    public IReadOnlyDictionary<string, McpConnectOutcome> McpOutcomes => _mcpOutcomes;

    private readonly Dictionary<string, McpConnectOutcome> _mcpOutcomes = [];

    private void RecordOutcome(McpServerSpec spec, McpConnectOutcome outcome) =>
        _mcpOutcomes[spec.Name] = outcome;

    /// <summary>
    /// 已发现的技能目录；未配置技能来源时为 null。
    /// </summary>
    /// <remarks>
    /// <b>为什么要暴露这个</b>：启动面板要显示"实际有哪些技能"，
    /// 而那必须与模型看到的是**同一份**——面板说 12 个、模型只看到 10 个，
    /// 用户就会去查一个不存在的配置问题。
    ///
    /// <para>
    /// <b>惰性求值且缓存</b>：<see cref="SkillDiscovery.Discover"/> 要扫三个目录，
    /// 启动面板与后续渲染都会读它。每次都扫会让启动变慢，而技能集合
    /// 在一次会话内不会变（<c>LoadAsync</c> 才每次都重读正文）。
    /// </para>
    /// </remarks>
    public SkillCatalog? SkillCatalog => _skillCatalog ??= _skills?.Discover();

    private SkillCatalog? _skillCatalog;

    /// <summary>L1 偏好注入器；未启用记忆时为 null。</summary>
    /// <remarks>
    /// 为 null 就是"这两条数据流关闭"的表达：运行时完全不读记忆，
    /// 也不会有任何偏好内容进入提示（验收 6 的"可禁用"）。
    /// </remarks>
    public IMemoryInjector? Memory { get; }

    /// <summary>记忆存储；未启用记忆时为 null。<c>/memory</c> 用它列出全部产物（含未启用）。</summary>
    public MemoryStore? MemoryStore { get; }

    /// <summary>当前工作区。<c>/memory</c> 用它判断作用域是否匹配。</summary>
    public string MemoryWorkspace => _workspace;

    /// <summary>
    /// 建立 dispatcher 并注册全部工具。
    /// </summary>
    /// <remarks>
    /// 工具集是「最小可信集 + 显式开启」：文件读写默认有，shell 与 MCP 需要显式配置。
    /// 这一点两个入口必须一致，否则会出现"CLI 能做但桌面端不能做"的困惑。
    /// </remarks>
    public IToolDispatcher CreateDispatcher(IAgentStore? store) =>
        CreateDispatcher(_approver, store is null ? null : new FixedStoreAccessor(store));

    /// <summary>用访问点建立 dispatcher：内核路径下传入，使替换后自动取新实现。</summary>
    /// <remarks>
    /// 用指定的审批器建立 dispatcher。
    /// <para>
    /// <paramref name="approver"/> 在内核接线时传入的是**由内核解析得到的适配器**，
    /// 而不是构造本对象时那个实例——否则审批器又成了绕开内核的裸引用。
    /// </para>
    /// </remarks>
    public IToolDispatcher CreateDispatcher(IToolApprover approver, IStoreAccessor? store)
    {
        ArgumentNullException.ThrowIfNull(approver);

        // 已知无访问的工具（如 ask_user）不产生审批项：让用户先批准"允许提问"、
        // 再看到问题，等于把一次交互拆成两次。策略收得很窄，见 PermissionPolicyApprover。
        // 显式走 accessor 重载：审批器与存储都经访问点，避免重载解析产生歧义。
        // **预设装饰在内层**（Policy 包 Preset），这一句之前写反了。
        //
        // 实际顺序的效果是：PermissionPolicyApprover 先判"这个工具声明为无访问吗"，
        // 是就直接放行、不再往下问；否则交给 PresetApprover 决定问不问。
        //
        // 代价是 PresetApprover 的 AskOnRisk + IsInert 分支在生产里走不到
        // （外层的判据先命中）。两者判据逐字相同，所以结论一致——
        // 但这是一处**冗余**，不是"预设决定一切"。如实记在这里。
        var dispatcher = new ToolDispatcher(
            new PermissionPolicyApprover(new PresetApprover(approver, Permissions)) is var policy
                ? new FixedApproverAccessor(policy) : null,
            new ToolResourceGate(),
            _sessionId, "turn-1", _workspace,
            TimeSpan.FromMinutes(5),
            new WorkspacePathGuard(_workspace),
            store);

        // 文件工具来自 SDK，不是 CLI 自己那份——两个入口必须同源，
        // 否则路径校验、编码、大小限制会各走各的。
        // 文件能力经 seam 注入：换一个实现就能加沙箱或换成远程工作区。
        var files = new LocalFileSystem(_directory.Current);
        _files = files;
        // **资源键的基准必须与工具实际读写的目录一致**：用会话的有效目录，
        // 不用进程 CWD。换过目录或从别的目录启动时两者不同，
        // 而症状是同一个文件得到两个键、互斥失效。
        //
        // 用属性式设置而不是构造参数：加构造参数会改变公开签名（ApiCompat CP0002）。
        var readTool = new ReadFileTool(files);
        var writeTool = new WriteFileTool(files);
        readTool.UseResourceBase(_directory.Current);
        writeTool.UseResourceBase(_directory.Current);
        dispatcher.Register(readTool);
        dispatcher.Register(writeTool);
        // 搜索与编辑：没有 grep 的编码 agent 等于没有眼睛。
        // 都建在同一个 seam 上，所以将来的沙箱实现自动覆盖它们。
        var globTool = new GlobTool(files);
        var grepTool = new GrepTool(files);
        var editTool = new EditFileTool(files);
        globTool.UseResourceBase(_directory.Current);
        grepTool.UseResourceBase(_directory.Current);
        editTool.UseResourceBase(_directory.Current);
        dispatcher.Register(globTool);
        dispatcher.Register(grepTool);
        dispatcher.Register(editTool);
        // 计划工具：ACP plan 的唯一数据源。两个入口都要有，否则
        // "CLI 能看计划、ACP 看不到"——正是入口能力不一致的老问题。
        dispatcher.Register(new TodoWriteTool());

        // 技能：本地 Markdown 指令，按需加载。
        // **不把正文塞进系统提示**：技能可以很长，而每轮真正用到的通常是零个。
        if (_skills is not null)
            dispatcher.Register(new SkillTool(_skills));

        // 换目录：模型读到"代码在 src/api 下"之后应当自己换过去，
        // 而不是每次写全路径。
        //
        // **shell 执行器要一起换根**，否则"模型以为换了、命令还在旧目录跑"——
        // 那种不一致只会表现为"命令找不到文件"，而原因看不出来。
        // 持久 shell 与后台作业不在此列：它们持有自己的进程与目录。
        // **文件工具要一并交出去**：换目录时它们的资源键基准也得换，
        // 否则键按旧目录算、读写按新目录走，同一个文件变成两个键。
        dispatcher.Register(new WorkingDirectoryTool(
            _directory,
            _directoryStore,
            files,
            _shellExecutor,
            [readTool, writeTool, globTool, grepTool, editTool]));

        // 子 agent：把自包含的任务丢出去做，中间过程不进主对话的上下文。
        //
        // **深度到上限就不再注册这个工具**：这是防无限递归的唯一屏障。
        // 靠"子 agent 自己克制"不可靠，而递归失控的失败形态是
        // "跑了几百层之后额度烧光"，没有任何能指向原因的线索。
        //
        // 子 agent 的工具集**不含 subagent 本身**（除非还没到上限），
        // 也不含 subagent_list/result 之外的编排工具。
        if (_delegationDepth < _subagents.MaxDepth)
        {
            dispatcher.Register(new SubagentTool(
                _subagents,
                request => CreateSubagentRuntime(
                    request, _delegationDepth, approver, files,
                    readTool, writeTool, globTool, grepTool, editTool),
                _sessionId, "turn-1"));
        }

        dispatcher.Register(new SubagentListTool(_subagents));
        dispatcher.Register(new SubagentResultTool(_subagents));

        // 会话目标：跨轮次的完成判据。**不做自动续轮**——见 D-33。
        // 子 agent 不给这三个工具：目标属于"主对话在追的这件事"，
        // 而子 agent 是一次性的自包含任务，给它立目标毫无意义。
        dispatcher.Register(new CreateGoalTool(_goal));
        dispatcher.Register(new GetGoalTool(_goal));
        dispatcher.Register(new UpdateGoalTool(_goal));

        // 计划模式：模型调 exit_plan_mode 提交完整 Markdown 计划，
        // 工具**阻塞**等用户审阅（dsh 的做法），批准后同一轮继续。
        // 它不执行命令，所以不受 shell 开关约束。
        dispatcher.Register(new ExitPlanModeTool(_askUserHost, _planMode));

        // 后台作业：让模型启动长任务而不占住整轮。
        // **与 shell 做的是同一件事，区别只在"要不要等"**——所以它归在同一
        // 个开关下（`DOUGONG_SHELL=0` 时一起关掉），而不是另给一个开关。
        // 分开开关会让用户以为"禁了 shell 就安全了"，而作业照样能执行命令。
        if (_shellEnabled)
        {
            // 持久 shell：与 shell 工具同一开关（它做的是同一件事的另一形态）。
            // **必须随会话释放**：它持有子进程句柄。
            _persistentShell = new PersistentShell(_workspace);
            dispatcher.Register(new PersistentShellTool(_persistentShell));

            var jobs = new JobRegistry(_workspace);
            _jobRegistry = jobs;
            dispatcher.Register(new JobStartTool(jobs, _sessionId));
            dispatcher.Register(new JobOutputTool(jobs));
            dispatcher.Register(new JobStopTool(jobs));
            dispatcher.Register(new JobListTool(jobs, _sessionId));
        }

        // 联网抓取：默认关闭。**这是唯一会主动向外发请求的工具**，
        // 而"我的 agent 会不会把内部 URL 发出去"是用户该自己决定的事。
        // 打开方式：DOUGONG_WEB_FETCH=1。
        if (CreateWebFetchTool() is { } webFetch)
            dispatcher.Register(webFetch);

        // 工作区必须显式传：命令策略用它判"cd 越界"。
        // 不传时 ShellTool 会退回进程当前目录，那是启动时的工作目录，
        // 与这次会话的工作区不一定相同——守卫会拦错地方。
        //
        // **执行器要留一个引用**：会话换目录时它也要跟着换根
        // （见上面的 working_directory 注册），而内联构造就拿不到了。
        if (_shellEnabled)
        {
            _shellExecutor = new LocalShellExecutor(_directory.Current);
            dispatcher.Register(new ShellTool(
                _shellExecutor, timeout: null, maxOutputBytes: 64 * 1024, workspace: _directory.Project));
        }

        return dispatcher;
    }

    /// <summary>
    /// 为一个子 agent 造**独立的**运行时与工具集。
    /// </summary>
    /// <remarks>
    /// <b>"独立"是这条能力的全部意义</b>，三件事必须各自成立：
    /// <list type="number">
    /// <item><b>独立历史</b>：<see cref="AgentRunRequest.History"/> 传空。
    /// 共用主对话的历史等于子 agent 就是主对话，那省不下任何上下文。</item>
    /// <item><b>独立存储</b>：子 agent 不落盘。给它一个 store 会让它的中间记录
    /// 出现在会话目录里，而用户 <c>--list</c> 时会看到一堆莫名其妙的会话。
    /// 代价是子 agent 不可恢复——它是一次性的，见 D-32。</item>
    /// <item><b>不注册 <c>subagent</c> 工具</b>（除非还没到深度上限）：
    /// 否则可以无限往下委派。</item>
    /// </list>
    ///
    /// <para>
    /// <b>但工具集本身要共享</b>：子 agent 若没有 read/write/shell，
    /// 它能做的事只剩"空想"。它复用父会话的 <see cref="LocalFileSystem"/>
    /// 与执行器实例，因此换目录、资源键等行为完全一致。
    /// </para>
    ///
    /// <para>
    /// <b>不共享审批器</b>：子 agent 的调用不逐次问用户——那会在一次委派里
    /// 弹十几次确认，而用户只批准了"把这个任务交出去"这一件事。
    /// 但**拦截器仍然生效**（它在审批之前跑），所以规则类限制不失效。
    /// </para>
    /// </remarks>
    private IAgentRuntime CreateSubagentRuntime(
        AgentRunRequest request,
        int depth,
        IToolApprover approver,
        LocalFileSystem files,
        params IFileResourceKeyOwner[] keyOwners)
    {
        // 子 dispatcher：独立实例，只装"干活用的"工具。
        // 用访问点重载（第一个参数是 IApproverAccessor）：裸实例重载会把
        // 审批器固定下来，而这里希望它与父会话共用同一个当前审批器。
        var childDispatcher = new ToolDispatcher(
            new PermissionPolicyApprover(approver),
            new ToolResourceGate(),
            request.SessionId, request.TurnId, _directory.Project,
            TimeSpan.FromMinutes(5),
            new WorkspacePathGuard(_directory.Project),
            store: null);

        // 文件与搜索工具：与父会话同一批实体（同一 LocalFileSystem、同一基准）。
        childDispatcher.Register(new ReadFileTool(files));
        childDispatcher.Register(new WriteFileTool(files));
        childDispatcher.Register(new GlobTool(files));
        childDispatcher.Register(new GrepTool(files));
        childDispatcher.Register(new EditFileTool(files));

        if (_shellEnabled) childDispatcher.Register(new ShellTool(_workspace));

        // 更深一层：还没到上限时允许它继续委派，共用同一个注册表
        // （所以并发上限是跨层级的总数，不是每层各四份）。
        // **深度必须显式传下去**。这里曾经用 `_delegationDepth + 1` 判断，
        // 而 `_delegationDepth` 是同一个 SessionComposition 实例的只读字段——
        // 递归调用自己时它永远是初始值，于是每一层都算出同样的结论，
        // **深度限制实际不生效**。子 agent 自己再开子 agent，层数不受控。
        //
        // 检查没抓到这一条：它只验了判定式的算式，没验真实嵌套。
        if (depth + 1 < _subagents.MaxDepth)
        {
            childDispatcher.Register(new SubagentTool(
                _subagents,
                r => CreateSubagentRuntime(r, depth + 1, approver, files, keyOwners),
                request.SessionId, request.TurnId));
        }

        childDispatcher.Register(new SubagentListTool(_subagents));
        childDispatcher.Register(new SubagentResultTool(_subagents));

        IChatClient childClient = _liveHarnessCapture?.WrapClient(_client) ?? _client;
        if (_explicitOutputTokens is { } maximum) childClient = LiveHarnessCaptureHost.ApplyExplicitOutput(childClient, maximum);
        var runtime = new LoopAgentRuntime(childClient, childDispatcher, store: null)
        {
            Memory = Memory,
            MemoryWorkspace = _workspace,
            PromptBuilder = CreatePromptBuilder(),
            Time = CreateTimeContext(),
            Directory = _directory,
            RepeatDetection = new RepeatToolReminder(),
            ReasoningEffort = _reasoningEffort,
            // **不给 PlanMode**：子 agent 没有人在看它的计划，等审阅会永久阻塞。
        };
        return ObserveLongTasks(runtime);
    }

    /// <summary>
    /// 系统提示词的分节组装器。
    /// </summary>
    /// <remarks>
    /// <b>为什么由这里给而不是每个入口自己拼</b>：REPL 与 ACP 曾各写一套装配，
    /// 结果是能力不一致。提示词是同一类东西——各拼一份必然会漂移，
    /// 而漂移的表现是"CLI 里模型会先搜索，ACP 里它直接猜路径"。
    /// <para>
    /// 只注册与**工具无关的事实**（工作区、文件工具纪律）。需要具体工具知识的
    /// 分节（如 shell 沙箱边界）等有沙箱之后再加——现在写进去等于声明没有的能力。
    /// </para>
    /// </remarks>
    /// <remarks>
    /// <b>顺序即优先级</b>：工作区在哪（100）→ 这个项目的约定（150）→ 工具纪律（200）。
    /// 先立坐标，再给上下文，最后才是怎么用工具。
    /// <para>
    /// 全局指令目录取自 <see cref="DougongHome"/>：与配置、凭据同处一个根，
    /// 用户搬 home 时它跟着搬。
    /// </para>
    /// </remarks>
    public SystemPromptBuilder CreatePromptBuilder() =>
        new SystemPromptBuilder()
            .Add(new WorkspaceSection())
            .Add(new WorkspaceInstructionsSection(DougongHome.Root))
            // 计划模式的分节排在工具纪律之前：它是"这一轮怎么工作"，
            // 比"工具怎么用"更靠前。
            .Add(new PlanModeSection(() => _planMode.IsActive))
            .Add(new FileToolPolicySection());

    /// <summary>
    /// 时间上下文；<c>DOUGONG_TIME_CONTEXT=0</c> 关闭。
    /// </summary>
    /// <remarks>
    /// <b>默认开启</b>：模型没有时钟时，"今天"、"上周"、"三天前"这些判断全错，
    /// 而代价是每 10 分钟一条几十字节的消息。
    /// <para>
    /// <b>可关</b>：自动化场景（批量脚本、检查套件）不需要它，而那些场景跑得最多——
    /// 一条每次都变的读数会让"同一输入产生同一请求"不成立。
    /// </para>
    /// </remarks>
    public static TimeContext? CreateTimeContext() =>
        Environment.GetEnvironmentVariable("DOUGONG_TIME_CONTEXT") is "0" or "false"
            ? null
            : new TimeContext();

    /// <summary>
    /// 大结果落盘的存储；<c>DOUGONG_SPILL=0</c> 时关闭。
    /// </summary>
    /// <remarks>
    /// <b>可关</b>：它会在工作区里写文件。用户在一个"只读分析"的场景里未必
    /// 希望多出一个 <c>.dougong/spill</c> 目录，所以给它一个开关。
    /// <para>
    /// <b>默认开</b>：截断的结果若不落盘，模型对中间段的唯一出路是重跑命令，
    /// 那更贵也可能拿不到同样结果。落盘是更省的选择。
    /// </para>
    /// </remarks>
    /// <summary>
    /// 释放会话持有的进程资源。
    /// </summary>
    /// <remarks>
    /// <b>必须释放后台作业注册表</b>：它持有子进程句柄。不释放的话，
    /// REPL 退出后那些进程继续跑——一个 <c>npm test</c> 派生的十几个子进程
    /// 会变成孤儿，占着端口与文件锁，而用户以为它们已经停了。
    /// <para>
    /// 这里不释放 MCP 注册器与内核宿主：它们由调用方按特定顺序释放
    /// （先注销工具、再断客户端、最后内核），顺序错了会让内核对"停用"的
    /// 判定停在半路。见 <c>Program.cs</c> 的退出路径。
    /// </para>
    /// </remarks>
    /// <remarks>
    /// <b>子 agent 必须先停</b>：它们还在跑的时候释放文件系统与作业注册表，
    /// 会让子 agent 的下一次工具调用打在一个已释放的对象上。而它们本身是
    /// 后台任务，不会因为宿主 Dispose 而自动停。
    /// <para>
    /// 这里**同步等待有界时间**：<c>Dispose</c> 的签名是同步的，
    /// 而子 agent 的退出是异步的。等 5 秒是为了"让它们收尾"，不是因为
    /// 5 秒一定能等完——超时之后仍然继续释放，卡死的子 agent
    /// 不该让整个宿主退不出去。
    /// </para>
    /// </remarks>
    public void Dispose()
    {
        // 先停子 agent（它们会用到下面这些资源）。
        try
        {
            _subagents.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // 子 agent 退出时的异常不该阻止宿主继续释放。
        }

        // 顺序无关：两者互不依赖，都是"结束自己持有的子进程"。
        _jobRegistry?.Dispose();
        _jobRegistry = null;

        _persistentShell?.Dispose();
        _persistentShell = null;
    }

    /// <summary>
    /// 联网抓取工具；<c>DOUGONG_WEB_FETCH</c> 未开启时返回 null。
    /// </summary>
    /// <remarks>
    /// <b>默认关闭</b>：这是唯一会主动向外发请求的工具，而"我的 agent 会不会
    /// 把内部 URL 发出去"该由用户决定，不该由 SDK 替他决定。
    /// <para>
    /// <b>打开方式</b>：<c>DOUGONG_WEB_FETCH=1</c>。与其它开关一致，
    /// 用"未设置即关闭"，而不是"设置即关闭"——前者的默认值是安全的那个。
    /// </para>
    /// </remarks>
    public static WebFetchTool? CreateWebFetchTool()
    {
        if (Environment.GetEnvironmentVariable("DOUGONG_WEB_FETCH") is not ("1" or "true"))
            return null;

        // 超时给 30 秒：文档页通常几秒内回来，而慢站点不该让整轮卡死。
        // 这个值与工具超时是两层保险——外层拦"完全没响应"，这里拦"太慢"。
        // **必须走 OutboundHttp**：WebFetchTool 的注释自己就写着
        // "自己 new HttpClient() 会绕过宿主代理"。它的唯一调用点曾经正是
        // 裸 new HttpClient——于是企业环境里抓网页不走代理、单独超时，
        // 而模型 API 那条是正常的。
        return new WebFetchTool(OutboundHttp.Create(Log.Warning, TimeSpan.FromSeconds(30)));
    }

    public SpillStore? CreateSpillStore() =>
        Environment.GetEnvironmentVariable("DOUGONG_SPILL") is "0" or "false"
            ? null
            : new SpillStore(_workspace);

    /// <summary>
    /// 建立运行时。用量记账在这里包一层，两个入口自动都有账目。
    /// </summary>
    /// <remarks>
    /// 压缩的摘要器复用同一个连接器：压缩与对话用同一模型，
    /// 避免为摘要单独引入一个 provider 配置。
    /// </remarks>
    public LoopAgentRuntime CreateRuntime(
        IToolDispatcher dispatcher, IAgentStore? store, UsageLedger? ledger = null) =>
        CreateRuntime(
            new FixedDispatcherAccessor(dispatcher),
            store is null ? null : new FixedStoreAccessor(store), ledger);

    internal IAgentRuntime ObserveLongTasks(IAgentRuntime runtime) => _liveHarnessCapture?.WrapRuntime(runtime) ?? runtime;

    /// <summary>用访问点建立运行时；语义同 <see cref="CreateDispatcher(IToolApprover, IStoreAccessor?)"/>。</summary>
    public LoopAgentRuntime CreateRuntime(
        IDispatcherAccessor dispatcher, IStoreAccessor? store, UsageLedger? ledger = null)
    {
        IChatClient effective = ledger is null
            ? _client
            : new UsageRecordingChatClient(
                _client, ledger, _sessionId,
                _client.ProtocolName(), _client.ModelName(), ChatProtocol.OpenAiChatCompletions);
        if (_liveHarnessCapture is not null) effective = _liveHarnessCapture.WrapClient(effective);
        if (_explicitOutputTokens is { } maximum) effective = LiveHarnessCaptureHost.ApplyExplicitOutput(effective, maximum);

        // 偏好在两条返回路径上都要接：漏掉一条就会出现
        // "开了压缩就没偏好"这类分支相关的怪事。
        // 系统提示同理——它现在是分节组装出来的，漏接一条路径就等于完全没有。
        var promptBuilder = CreatePromptBuilder();

        if (_contextWindow <= 0)
            return new LoopAgentRuntime(effective, dispatcher, store)
            {
                Memory = Memory,
                MemoryWorkspace = _workspace,
                PromptBuilder = promptBuilder,
                Time = CreateTimeContext(),
                Directory = _directory,
                Skills = _skills,
                RepeatDetection = _repeatDetection,
                Goal = _goal,
                Retry = RetryPolicy.Default,
                Spill = CreateSpillStore(),
                PlanMode = _planMode,
                ReasoningEffort = _reasoningEffort,
            };

        return new LoopAgentRuntime(
            effective, dispatcher, store,
            new ContextLimits
            {
                ContextWindowTokens = _contextWindow,
                // **这里传的是单次请求预留，不是模型的输出容量上限。**
                // 配置里的 max_output_tokens 是"这个模型最多能吐多长"，
                // 可以是 1048576 与窗口同大；拿它算预算会算出负数。
                // 请求预留是我方准备让模型写多少，与模型容量无关。
                RequestOutputReserve = RequestOutputReserve,
            },
            // 头尾条数用默认值（结构约束），比例用装配期读到的值——
            // 不在这里重新读环境变量，否则 --doctor 校验的和实际用的可能不是同一组数。
            new SlidingWindowCompactor(triggerRatio: TriggerRatio, retainRatio: RetainRatio),
            (transcript, ct) => SummarizeAsync(effective, transcript, ct))
        {
            Memory = Memory,
            MemoryWorkspace = _workspace,
            PromptBuilder = promptBuilder,
            Time = CreateTimeContext(),
            Directory = _directory,
            // **这两项在两条分支上都要写**（与上面 Memory/PromptBuilder 同一道理：
            // 漏一条返回路径就等于完全没有），而它们曾经只加在非压缩分支上。
            // REPL 常态传 contextWindow
            // （`dougong model` 必写该配置），于是技能目录从不注入、
            // 重复检测从不触发，而组件本身都正常：症状是"功能在，但永远不生效"。
            Skills = _skills,
            RepeatDetection = _repeatDetection,
            Goal = _goal,
            // 交互场景打开重试：一次瞬时 429 不该结束整轮。
            // SDK 默认不重试（自动化要确定性），这里是我们替用户做的选择。
            Retry = RetryPolicy.Default,
            // 大结果落盘到工作区下的 .dougong/spill，模型可用 read_file 取回。
            Spill = CreateSpillStore(),
            PlanMode = _planMode,
        };
    }

    /// <summary>
    /// 连接全部 MCP server 并注册其工具，返回需要随会话释放的注册器。
    /// </summary>
    /// <remarks>
    /// 连不上不阻止启动，但必须报错——静默跳过会让用户以为工具已就绪。
    /// </remarks>
    /// <param name="transportFactory">
    /// 可选的传输工厂。为 null 时用内置的 stdio / HTTP 两种构造。
    /// 提供后由它决定每个 server 用什么传输——这是第三方扩展新传输的入口，
    /// **不需要修改本方法**（G16）。
    /// <para>
    /// 参数是规格与日志出口；返回的传输由调用方负责（MCP SDK 会接管其生命周期）。
    /// </para>
    /// </param>
    public async Task<(IReadOnlyList<McpToolRegistry> Registries,
        IReadOnlyList<ModelContextProtocol.Client.McpClient> Clients)> ConnectMcpAsync(
        IToolDispatcher dispatcher,
        TextWriter log,
        CancellationToken cancellationToken = default,
        Func<McpServerSpec, TextWriter, ModelContextProtocol.Client.IClientTransport>? transportFactory = null)
    {
        var registries = new List<McpToolRegistry>();
        var clients = new List<ModelContextProtocol.Client.McpClient>();

        foreach (var spec in _mcpServers)
        {            try
            {
                ModelContextProtocol.Client.IClientTransport transport = transportFactory is not null
                    ? transportFactory(spec, log)
                    : spec.IsHttp
                    ? new ModelContextProtocol.Client.HttpClientTransport(
                        new ModelContextProtocol.Client.HttpClientTransportOptions
                        {
                            Name = spec.Name,
                            Endpoint = spec.Endpoint!,
                            // Streamable HTTP 是当前标准；SSE 已废弃，不提供开关。
                            TransportMode = ModelContextProtocol.Client.HttpTransportMode.StreamableHttp,
                            ConnectionTimeout = TimeSpan.FromSeconds(60),
                        },
                        null)
                    : new ModelContextProtocol.Client.StdioClientTransport(
                        new ModelContextProtocol.Client.StdioClientTransportOptions
                        {
                            Name = spec.Name,
                            Command = spec.Command
                                ?? throw new InvalidOperationException("stdio server 缺少 command。"),
                            Arguments = [.. spec.Arguments],
                            // 不继承宿主环境：与 shell 工具同理，密钥不能交给远端进程。
                            InheritEnvironmentVariables = false,
                        },
                        null);
                var client = await ModelContextProtocol.Client.McpClient.CreateAsync(
                    transport, null, null, cancellationToken).ConfigureAwait(false);
                clients.Add(client);

                var registry = await McpToolRegistry.ConnectAsync(
                    dispatcher, spec.Name, client, cancellationToken).ConfigureAwait(false);
                registries.Add(registry);

                // 结局记在**配置项自己身上**：调用方拿到的 `_mcpServers` 是同一个
                // 列表对象，于是"配置了几台、连上了几台"两件事合得起来。
                // 只写日志的话，启动面板只能显示 configured——而用户会以为它在工作。
                RecordOutcome(spec, new McpConnectOutcome(
                    Connected: true, registry.ToolCount, Error: null));

                log.WriteLine($"MCP '{spec.Name}'：已桥接 {registry.ToolCount} 个工具");
            }
            catch (Exception ex)
            {
                RecordOutcome(spec, new McpConnectOutcome(
                    Connected: false, ToolCount: 0, Error: ex.GetType().Name));

                log.WriteLine($"MCP '{spec.Name}' 连接失败：{ex.GetType().Name}: {ex.Message}");
            }
        }

        return (registries, clients);
    }

    /// <summary>用同一个连接器生成摘要；失败由循环降级为"保留原历史"。</summary>
    private static async ValueTask<string> SummarizeAsync(
        IChatClient client, string transcript, CancellationToken cancellationToken)
    {
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System,
                "把下面的对话历史压缩成要点，保留任务目标、已做的决定、失败过的尝试与未完成事项。"
                + "不要编造未出现的内容。只输出摘要正文。"),
            new(ChatRole.User, transcript),
        };

        var builder = new System.Text.StringBuilder();
        await foreach (var update in client.GetStreamingResponseAsync(
            messages, cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            if (update.Text is { Length: > 0 } chunk) builder.Append(chunk);
        }

        return builder.ToString();
    }

    /// <summary>解析 <c>DOUGONG_MCP_SERVERS</c>：分号分隔，每个形如 <c>name=command args</c>。</summary>
    public static IReadOnlyList<McpServerSpec> ParseMcpServers() =>
        ParseServers(Environment.GetEnvironmentVariable("DOUGONG_MCP_SERVERS"));

    /// <summary>
    /// 解析一段 server 配置文本。
    /// </summary>
    /// <remarks>
    /// 独立成可传入文本的方法，让检查项能验证解析规则而不依赖进程环境变量。
    /// 直接读环境变量的写法无法被测试——改环境会影响并行执行的其他用例。
    /// </remarks>
    public static IReadOnlyList<McpServerSpec> ParseServers(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];

        var results = new List<McpServerSpec>();
        foreach (var entry in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = entry.IndexOf('=');
            if (separator <= 0) continue;

            var name = entry[..separator].Trim();
            var commandLine = entry[(separator + 1)..].Trim();
            if (name.Length == 0 || commandLine.Length == 0) continue;

            // 三种形态，靠值的前缀区分，保持 `name=command args` 的老写法不变：
            //   name=/path/to/server args        → stdio
            //   name=http://host/mcp             → Streamable HTTP
            //   name=https://host/mcp            → Streamable HTTP（TLS）
            if (commandLine.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || commandLine.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                if (Uri.TryCreate(commandLine, UriKind.Absolute, out var endpoint))
                    results.Add(McpServerSpec.Http(name, endpoint));
                continue;
            }

            var parts = commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0) continue;

            results.Add(McpServerSpec.Stdio(name, parts[0], parts[1..]));
        }

        return results;
    }
}

/// <summary>
/// ACP 会话的装配：把「一个 ACP 会话需要哪些零件」集中在一处。
/// </summary>
/// <remarks>
/// 独立成方法而不是内联在 <c>Program</c> 的 lambda 里：测试必须走**同一条路径**，
/// 否则测的是测试自己的装配，不是生产装配。
/// 这个区别在本次改动里立刻显现——spike 手写装配时漏了用量记账，
/// 而真实 CLI 有，于是测试报告"ACP 没有账目"，实际是测试装置的问题。
/// </remarks>
/// <summary>
/// 把 <see cref="SessionComposition"/> 的生命周期接进 <c>SessionResources</c>。
/// </summary>
/// <remarks>
/// <b>为什么需要这层包装</b>：<see cref="SessionComposition"/> 实现的是同步
/// <see cref="IDisposable"/>，而 <c>SessionResources</c> 要 <see cref="IAsyncDisposable"/>。
/// 直接在调用处 <c>new Wrapper(...)</c> 会让"忘了挂"这种错误重复出现——
/// 包成一个有名字的类型，至少读代码时能看出它是一项资源。
/// </remarks>
internal sealed class CompositionLifetime(SessionComposition composition) : IAsyncDisposable
{
    public ValueTask DisposeAsync()
    {
        composition.Dispose();
        return ValueTask.CompletedTask;
    }
}

public static class AcpComposition
{
    /// <summary>
    /// 构造一个 ACP 会话的运行时与 dispatcher。
    /// </summary>
    /// <param name="approver">
    /// 审批器。生产路径传入 <see cref="AcpApprover"/>；测试可传固定策略。
    /// </param>
    /// <param name="storePath">会话日志路径；null 表示不持久化。</param>
    /// <param name="onMcpError">MCP 连接错误的输出出口。</param>
    /// <param name="hostAccessor">
    /// 延迟取 ACP host。<c>ask_user</c> 工具要向客户端发请求，而 host 在装配之后才存在，
    /// 因此用委托而不是直接传实例——与 <see cref="AcpApprover"/> 同样的处理。
    /// </param>
    public static async Task<AcpSessionRuntime> ComposeAsync(
        AcpSessionContext context,
        IChatClient client,
        IToolApprover approver,
        string? storePath,
        TextWriter onMcpError,
        Func<AcpAgentHost>? hostAccessor = null,
        CancellationToken cancellationToken = default)
    {
        var store = storePath is null ? null : OpenStore(storePath, context.SessionId);

        var composition = await SessionComposition.CreateAsync(
            context.SessionId, context.Workspace, client, approver,
            SessionComposition.ResolveMemoryDirectory(
                storePath is null
                    ? Path.Combine(context.Workspace, ".dougong")
                    : (Path.GetDirectoryName(Path.GetFullPath(storePath)) ?? context.Workspace)),
            cancellationToken,
            sessionLogPath: storePath).ConfigureAwait(false);

        // 账目：与 REPL 一样包一层装饰器。
        var ledger = new UsageLedger();

        // 内核接线（G14）：默认启用，与 REPL 一致。DOUGONG_KERNEL=0 退回直连。
        var useKernel = Environment.GetEnvironmentVariable("DOUGONG_KERNEL") is not "0" and not "false";

        IReadOnlyList<McpToolRegistry> registries = [];
        IReadOnlyList<ModelContextProtocol.Client.McpClient> clients = [];
        KernelAgentHost? kernelHost = null;
        IAgentRuntime runtime;
        IToolDispatcher dispatcher;

        if (useKernel)
        {
            kernelHost = await KernelAgentHost.CreateAsync(
                store,
                async (resolvedApprover, resolvedStore, ct) =>
                {
                    var built = composition.CreateDispatcher(resolvedApprover, resolvedStore);
                    // 提问工具只在有 ACP 客户端可问时注册：没有 host 就没有人回答。
                    if (hostAccessor is not null)
                        built.Register(new AcpElicitationTool(hostAccessor(), context.SessionId));

                    var (connectedRegistries, connectedClients) =
                        await composition.ConnectMcpAsync(built, onMcpError, ct)
                            .ConfigureAwait(false);
                    registries = connectedRegistries;
                    clients = connectedClients;
                    return built;
                },
                (resolvedDispatcher, resolvedStore) =>
                    composition.CreateRuntime(resolvedDispatcher, resolvedStore, ledger),
                approver,
                // ACP 模式下 stdout 归协议，诊断必须走调用方给的出口。
                diagnostics: onMcpError,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            runtime = kernelHost.ResolveRuntime();
            // 会话记录里的 dispatcher 与 runtime 出自**同一次**内核装配，
            // 因此仍由内核托管：它只用于诊断/一致性检查，不在会话层派发工具
            // （派发发生在运行时内部，已经过内核租约）。
            dispatcher = kernelHost.ResolveDispatcherView()
                ?? throw new InvalidOperationException(
                    "内核已启用但解析不到 IToolDispatcher：插件装配不完整。");
            onMcpError.WriteLine("[acp] kernel=enabled（运行能力由内核解析）");
        }
        else
        {
            dispatcher = composition.CreateDispatcher(store);
            if (hostAccessor is not null)
                dispatcher.Register(new AcpElicitationTool(hostAccessor(), context.SessionId));

            var (connectedRegistries, connectedClients) = await composition
                .ConnectMcpAsync(dispatcher, onMcpError, cancellationToken)
                .ConfigureAwait(false);
            registries = connectedRegistries;
            clients = connectedClients;
            runtime = composition.CreateRuntime(dispatcher, store, ledger);
        }

        // 注册器与客户端都要随会话释放：否则子进程与注册长期挂着。
        // 释放顺序与创建相反：先注销工具注册，再断开客户端，最后释放内核。
        List<IAsyncDisposable> resources = [.. registries];
        resources.AddRange(clients);
        if (kernelHost is not null) resources.Add(kernelHost);

        // **后台作业也要随会话释放**：它持有子进程句柄。会话结束时不停它们，
        // 那些进程会继续跑——用户看到的是"关掉了会话但 CPU 还在转"。
        resources.Add(new CompositionLifetime(composition));

        runtime = composition.ObserveLongTasks(runtime);
        return new AcpSessionRuntime(runtime, dispatcher) { SessionResources = resources };
    }

    private static IAgentStore? OpenStore(string path, string sessionId)
    {
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            return JsonlAgentStore.OpenAsync(path, sessionId).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"会话存储打开失败：{ex.Message}", ex);
        }
    }
}

/// <summary>MCP 传输形态。</summary>
/// <remarks>
/// 显式枚举而不是靠"哪个字段非空"推断：后者无法容纳第四种形态，
/// 而第三方需要新传输时不该被迫改这个类型（G16）。
/// </remarks>
public enum McpTransportKind
{
    /// <summary>子进程 + stdin/stdout。</summary>
    Stdio,

    /// <summary>Streamable HTTP（含 TLS）。</summary>
    Http,
}

/// <summary>一个 MCP server 的启动规格。</summary>
/// <param name="Command">stdio 形态的可执行文件；HTTP 形态为 null。</param>
/// <param name="Endpoint">HTTP 形态的端点；stdio 形态为 null。</param>
public sealed record McpServerSpec(
    string Name,
    string? Command,
    IReadOnlyList<string> Arguments,
    Uri? Endpoint,
    McpTransportKind Kind = McpTransportKind.Stdio)
{
    public bool IsHttp => Kind is McpTransportKind.Http;

    /// <summary>
    /// 最近一次连接的结局；<c>null</c> 表示还没尝试过。
    /// </summary>
    /// <remarks>
    /// <b>为什么要记在这里</b>：<see cref="SessionComposition.ConnectMcpAsync"/>
    /// 吞掉每台服务器的异常（连不上不该阻止启动），只往日志写一行。
    /// 于是"配置了"与"真连上了"在调用方看来完全一样——启动面板只能写
    /// <c>configured</c>，而用户会以为它在工作。
    ///
    /// <para>
    /// 用 <c>init</c> 属性而不是构造参数：后者改变公开签名，ApiCompat 会报
    /// CP0002（本仓库 6 个 SDK 包都启用了包校验）。
    /// </para>
    /// </remarks>
    public McpConnectOutcome? Outcome { get; init; }

    /// <summary>用 stdio 形态构造。</summary>
    public static McpServerSpec Stdio(string name, string command, IReadOnlyList<string> arguments) =>
        new(name, command, arguments, null, McpTransportKind.Stdio);

    /// <summary>用 HTTP 形态构造。</summary>
    public static McpServerSpec Http(string name, Uri endpoint) =>
        new(name, null, [], endpoint, McpTransportKind.Http);
}

/// <summary>
/// 一台 MCP server 的连接结局。
/// </summary>
/// <param name="Connected">是否连通。</param>
/// <param name="ToolCount">桥接到的工具数；未连通时为 0。</param>
/// <param name="Error">未连通时的简短原因；连通时为 null。</param>
/// <remarks>
/// <b>不是异常对象</b>：异常要保留栈、会拖住连接，而这个值只用于显示一行状态。
/// 需要的只有"成没成、几个工具、为什么没成"。
/// </remarks>
public sealed record McpConnectOutcome(bool Connected, int ToolCount, string? Error);

/// <summary>从连接器上取用于记账标签的模型名与协议名。</summary>
/// <remarks>
/// 连接器是任意 <see cref="IChatClient"/>，未必暴露这些信息；
/// 取不到时用占位值，不因为记账而影响调用。
/// </remarks>
public static class ChatClientLabels
{
    public static string ProtocolName(this IChatClient client) =>
        client is Dougong.Ai.HttpClientChatClient http ? http.Protocol.ToString() : "unknown";

    public static string ModelName(this IChatClient client) =>
        client.GetService(typeof(string)) as string ?? "unknown";
}
