using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Dougong.Agent;

/// <summary>
/// Dougong 的 agent 循环：直接驱动 <see cref="IChatClient"/>，自己控制轮次与工具派发。
/// </summary>
/// <remarks>
/// 这是 M1 候选对比之后选定的实现（见 docs/m1-candidate-comparison.md）。
/// 刻意不套 <c>FunctionInvokingChatClient</c>：任何会自行执行工具的中间件
/// 都会绕过 <see cref="IToolDispatcher"/>，破坏唯一执行入口。
/// <para>
/// 提交屏障的四个落点：用户输入、完整模型响应、工具调用开始、工具调用终态。
/// 任一处提交失败即停止运行，不重试也不降级。
/// </para>
/// <para>
/// 上下文压缩在每轮调用模型前检查一次，且是可选的：不传 <see cref="ContextLimits"/>
/// 即保持原有行为（把完整历史送进模型）。压缩失败或预算仍不足时**保留原历史并继续**
/// ——中断一个本来能跑的任务，比让它带着过长的上下文被 provider 拒绝更糟，也更难诊断。
/// </para>
/// </remarks>
public sealed class LoopAgentRuntime : IAgentRuntime
{
    private readonly IChatClient _client;
    private readonly IDispatcherAccessor _dispatcher;
    private readonly IStoreAccessor? _store;
    private readonly ContextLimits? _limits;
    private readonly IContextCompactor? _compactor;
    private readonly Func<string, CancellationToken, ValueTask<string>>? _summarize;

    /// <summary>
    /// 待注入的重复调用提醒。
    /// </summary>
    /// <remarks>
    /// <b>攒到下一次请求再发</b>：工具调用发生在一次请求之后，那时已经没有
    /// "当前请求"可以附加消息了。留到下一轮请求是唯一的时机——
    /// 也够用：模型下一次判断要不要重复时就会看到。
    /// </remarks>
    private readonly List<string> _pendingReminders = [];

    /// <summary>
    /// L1 偏好注入器。为 null 时不注入任何偏好。
    /// </summary>
    /// <remarks>
    /// 用 <c>init</c> 属性而不是构造参数：后者会改变构造签名
    /// （ApiCompat 会报 CP0002，破坏已有调用的兼容性）。
    /// </remarks>
    public IMemoryInjector? Memory { get; init; }

    /// <summary>Builds temporary user context once per RunAsync. Never persisted or summarized.
    /// Exceptions stop the run; cancellation propagates. Retries reuse the same snapshot.</summary>
    public Func<AgentRunRequest, CancellationToken, ValueTask<string?>>? UserContext { get; init; }

    /// <summary>
    /// 当前工作区。memory 注入按它过滤作用域。
    /// </summary>
    /// <remarks>
    /// 只在使用 <see cref="Memory"/> 时才有意义；默认空串表示"未指定"，
    /// 此时只注入 <see cref="MemoryScope.User"/> 级偏好——跨工作区默认不传播。
    /// </remarks>
    public string MemoryWorkspace { get; init; } = string.Empty;

    /// <summary>
    /// 推理强度档位；null 表示不发送该参数，由 provider 用默认值。
    /// </summary>
    /// <remarks>
    /// <b>为什么必须有这个入口</b>：翻译层（<c>ThinkingParameters</c>）早就写好了，
    /// 三个协议各自实现了"中性档位 → 各家字段"的映射，但它从
    /// <see cref="ChatOptions.AdditionalProperties"/> 读 <c>dougong.reasoning-effort</c>
    /// ——而**没有任何一处往那里写**。结果是：能力完整、用户开不了，
    /// 与"界面能切但引擎不生效"是同一类假功能。
    ///
    /// <para>
    /// <b>中性值而不是 provider 字段名</b>：这里收的是
    /// <c>minimal</c> / <c>low</c> / <c>medium</c> / <c>high</c>，
    /// 由各协议自己翻译（OpenAI 用 <c>reasoning_effort</c>、Anthropic 用
    /// <c>thinking.budget_tokens</c> 或 <c>output_config.effort</c>）。
    /// 让宿主直接填 <c>reasoning_effort</c> 会把"哪家怎么叫"泄漏到配置里。
    /// </para>
    ///
    /// <para>
    /// 不做校验：未知值原样下发，provider 会自己忽略或报错。
    /// 在这里拦一道只会让"新增档位"需要改两处。
    /// </para>
    /// </remarks>
    public string? ReasoningEffort { get; init; }

    /// <summary>
    /// 本次运行使用的系统提示词全文；null 表示没有。
    /// </summary>
    /// <remarks>
    /// <b>为什么运行时需要持有它</b>：上下文构成里的"系统提示词"那一栏
    /// 只有运行时能算——提示词是它拼的，宿主手里没有最终文本。
    /// 不传就是 null，那一栏显示 0。
    /// <para>
    /// 用 <c>init</c> 属性而不是构造参数：后者会改构造签名（ApiCompat CP0002）。
    /// </para>
    /// </remarks>
    public string? SystemPrompt { get; init; }

    /// <summary>
    /// 分节组装器；提供时优先于 <see cref="SystemPrompt"/>。
    /// </summary>
    /// <remarks>
    /// <b>为什么两者并存</b>：<see cref="SystemPrompt"/> 是宿主给的一整段文本，
    /// 简单但不适合扩展——加一条规则就得在宿主里改原文。
    /// 组装器让 SDK 按"有哪些工具"决定给哪些纪律，宿主只需注册分节。
    /// <para>
    /// 两者都给时组装器胜出：混用会出现"分节说的和整段说的不一致"，
    /// 而模型无法判断哪个优先。要么用整段，要么用组装器，不并行。
    /// </para>
    /// </remarks>
    public SystemPromptBuilder? PromptBuilder { get; init; }

    /// <summary>
    /// 时间上下文；null 表示不注入。
    /// </summary>
    /// <remarks>
    /// <b>为什么要可选</b>：它每轮往对话里加一条 user 消息，会占预算。
    /// 自动化场景（批量脚本、测试）不需要它，而那些场景恰恰跑得最多。
    /// 默认由装配层决定开启，而不是 SDK 强加。
    /// </remarks>
    public TimeContext? Time { get; init; }

    /// <summary>
    /// 会话的工作目录；null 表示不注入目录上下文。
    /// </summary>
    /// <remarks>
    /// <b>为什么模型需要知道它在哪</b>：换过目录之后，相对路径按新目录解析。
    /// 提示里不出现当前目录时，模型会按原始项目猜路径，然后连续几次
    /// "文件不存在"——而它从错误里学到的东西是"这个文件不存在"，
    /// 不是"我在另一个目录"。
    /// <para>
    /// <b>与 <see cref="Time"/> 同一形态</b>：作为 user 角色的一行读数注入，
    /// 不进系统提示——它是随会话变化的运行时状态，不是行为纪律。
    /// 初始值与每次变更后的值都要到达模型（dsh 对此的要求是
    /// "必需的用户上下文快照，即使可选运行时上下文被禁用"）。
    /// </para>
    /// </remarks>
    public WorkingDirectory? Directory { get; init; }

    /// <summary>
    /// 技能发现来源；null 表示不注入技能目录。
    /// </summary>
    /// <remarks>
    /// <b>只注入"目录"，不注入正文</b>：给模型名字与一句描述，它自己决定要不要
    /// 用 <c>skill</c> 工具加载。全量塞进提示等于每轮都付这笔预算，
    /// 而大多数轮次一个技能都用不到。
    /// <para>
    /// <b>以 user 角色注入，不进系统提示</b>：与时间、目录同一判据——
    /// 它是"当前环境里有什么可用"，不是行为纪律。
    /// </para>
    /// </remarks>
    public SkillDiscovery? Skills { get; init; }

    /// <summary>
    /// 会话目标；null 表示不追踪。
    /// </summary>
    /// <remarks>
    /// <b>只记账，不驱动</b>：这里的职责是"每开始一轮就记一次"，
    /// 让轮次上限与 blocked 门槛有依据。**不做自动续轮**——
    /// 目标完成后不会自动开始下一轮，那是人或宿主的决定（见 D-33）。
    /// </remarks>
    public SessionGoal? Goal { get; init; }

    /// <summary>
    /// 重复调用检测；null 表示不检测。
    /// </summary>
    /// <remarks>
    /// <b>它只提醒，不阻止</b>：确实需要重试的场景（等编译产物、轮询状态）
    /// 会因阻止变成硬失败。而"卡在循环里"与"有意重试"的区别，
    /// 模型比我们更清楚——给它一条提示比替它做决定更合适。
    /// <para>
    /// <b>状态是会话级</b>：同一个实例在一轮内跨迭代保持，链不会在轮次边界清零。
    /// 但**跨轮不清零会让"用户让我再做一次同样的事"立刻触发提醒**——
    /// 那正是该清零的地方。所以每轮开始（RunAsync 入口）重置。
    /// </para>
    /// </remarks>
    public RepeatToolReminder? RepeatDetection { get; init; }

    /// <summary>
    /// 模型请求失败后的重试策略；null 表示不重试。
    /// </summary>
    /// <remarks>
    /// <b>为什么默认不重试</b>：重试改变的是"一次失败要等多久才告诉用户"，
    /// 而自动化场景（脚本、检查、批处理）要的是确定性——它们宁可快速失败，
    /// 也不愿在一个已经坏掉的端点上多等半分钟。
    /// <para>
    /// 装配层（CLI）显式打开它：交互场景里一次瞬时 429 不该结束整轮。
    /// </para>
    /// <para>
    /// <b>只在"整步可重跑"的边界生效</b>：流一旦向宿主产出过任何增量
    /// （文本、推理），就不再重试——那些增量已经 yield 出去了，
    /// 重发会让用户看到重复内容，而 SDK 没有撤回事件的能力。
    /// </para>
    /// </remarks>
    public RetryPolicy? Retry { get; init; }

    /// <summary>
    /// 计划模式；null 表示不做计划审阅。
    /// </summary>
    /// <remarks>
    /// <b>它拦的是"审阅前动手"</b>：激活时非只读工具被拒。
    /// 而"提交计划等审阅"由 <c>exit_plan_mode</c> 工具自己阻塞完成——
    /// 那不在运行时这里，因为它是工具内部的一次提问。
    /// <para>
    /// <b>默认 null</b>：自动化场景（脚本、检查）不需要人点头。
    /// </para>
    /// </remarks>
    public PlanMode? PlanMode { get; init; }

    /// <summary>
    /// 大结果落盘取回；null 表示被截断的原文不保存（只报省略了多少）。
    /// </summary>
    /// <remarks>
    /// <b>为什么要它</b>：超过 <see cref="ToolResultLimits.MaxContextChars"/> 的结果
    /// 会被截断，中间段对模型永久不可见——而"这个文件第 3000 行是什么"的答案
    /// 往往正好在那里。落盘后模型用已有的 <c>read_file</c> 就能取回。
    /// <para>
    /// <b>默认 null</b>：它会在工作区里写文件，属于宿主该显式选择的行为，
    /// 不是 SDK 该替用户决定的。CLI 装配时会打开它。
    /// </para>
    /// </remarks>
    public SpillStore? Spill { get; init; }



    /// <summary>用裸 dispatcher 构造：内部包成固定访问点（不参与替换）。</summary>
    public LoopAgentRuntime(
        IChatClient client,
        IToolDispatcher dispatcher,
        IStoreAccessor? store = null,
        ContextLimits? limits = null,
        IContextCompactor? compactor = null,
        Func<string, CancellationToken, ValueTask<string>>? summarize = null)
        : this(client, new FixedDispatcherAccessor(dispatcher), store, limits, compactor, summarize)
    {
    }

    /// <summary>
    /// 用访问点构造：每回合/每次派发都重新取当前 dispatcher。
    /// 内核路径下传入，使替换 dispatcher 后不再用旧实例。
    /// </summary>
    public LoopAgentRuntime(
        IChatClient client,
        IDispatcherAccessor dispatcher,
        IStoreAccessor? store = null,
        ContextLimits? limits = null,
        IContextCompactor? compactor = null,
        Func<string, CancellationToken, ValueTask<string>>? summarize = null)
    {
        _client = client;
        _dispatcher = dispatcher;
        _store = store;
        // 装配即校验：配置写错（窗口装不下输出）应当在此刻炸，
        // 而不是等用户第一次发消息、压缩器第一次算阈值时炸。
        // 对象初始化器那条路径绕过了 ContextLimits 的构造校验，所以这里必须补。
        _limits = limits?.Validate();
        _compactor = compactor;
        _summarize = summarize;
    }

    public async IAsyncEnumerable<AgentEvent> RunAsync(
        AgentRunRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        yield return new AgentEvent.RunStarted(request.SessionId, request.TurnId);

        // 每轮清零：用户说"再跑一次"时，那是一次新的开始，不是上一个循环的延续。
        RepeatDetection?.Reset();

        // 记一轮：目标的轮次上限与 blocked 门槛都基于这个数。
        // 只有 active 阶段才计数（见 SessionGoal.BeginRound）。
        Goal?.BeginRound();

        // **待注入的提醒也要清**。第一版只重置了检测链，提醒列表保留着：
        // 若上一轮在"已加入提醒但还没发出去"时结束（工具轮上限、取消、
        // 派发后的 yield break），那条提醒会漏到下一轮用户提问的第一条请求里。
        // 症状是"我什么都没重复，它却说我在重复"。
        _pendingReminders.Clear();

        // 屏障 1：用户输入必须在任何模型调用之前提交。
        // 提交失败即停止——不继续、不降级、不假装成功。
        if (await CommitOrNullAsync(StoreRecordKind.UserInput,
                    JsonSerializer.SerializeToElement(request.UserInput), cancellationToken)
                is { } inputFailure)
        {
            yield return inputFailure;
            yield break;
        }

        // 压缩只处理进入循环前的基线历史（request.History）。
        // 循环内部追加的 assistant/tool 交互不参与压缩：它们是最新的工作上下文，
        // 且必须成对保留——把其中一半压掉就会得到悬空的 tool_calls。
        //
        // **不复制 request.History**：这里只需要一个可重新赋值的变量（压缩成功时
        // 换成 replaced）。原先写成 `new List<AgentMessage>(request.History)`，
        // 在一次 run 里白白复制整个历史数组——5000 条时约 40KB 的无谓分配。
        // 后续所有读取都是只读，压缩路径也是返回新列表再赋值，因此原数组不会被改。
        IReadOnlyList<AgentMessage> baseline = request.History;
        string? userContext = null;
        Exception? contextFailure = null;
        try
        {
            if (UserContext is not null)
                userContext = await UserContext(request, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { contextFailure = ex; }
        if (contextFailure is not null)
        {
            yield return await FinishAsync(AgentRunOutcome.Failed,
                "本轮上下文组装失败：" + contextFailure.Message, cancellationToken).ConfigureAwait(false);
            yield break;
        }
        var contextMessageCount = string.IsNullOrWhiteSpace(userContext) ? 0 : 1;
        var temporaryTokens = contextMessageCount == 0 ? 0 : TokenBudget.Estimate(userContext!) + TokenBudget.Estimate(request.UserInput);
        var history = BuildHistory(baseline, request.UserInput, userContext);
        // 循环内追加的交互从这一下标开始；压缩时只替换它之前的前缀。
        var tailStart = history.Count;

        // 溢出恢复只用一次：provider 判定超限 → 强制压一次 → 重发同一请求。
        // 不做多次重试：真溢出压一次基本就够，压不动时再试只是白等。
        var overflowRecoveryUsed = false;

        // provider 回报的真实用量锚点。null 表示还没有可信基准——
        // 此时上下文总量只能纯估算，精度明显更差。
        UsageAnchor? usageAnchor = null;

        // 上一轮"系统提示 + 工具集"的指纹。provider 回报的 inputTokens
        // **包含这两个开销**，所以它们一变，旧锚点就不再是同一份提示的测量。
        // 不做这个检查的具体后果：MCP 连上后工具从 8 个变 12 个，
        // 而报告仍用旧锚点，显示一个偏小几百 token 的假数字。
        int? lastPromptSignature = null;

        for (var round = 0; round < request.MaxToolRounds; round++)
        {
            // ── 上下文构成报告 ────────────────────────────────────
            // **在压缩之后发**：压缩会改变历史，报告必须反映"将要发出的那个请求"。
            //
            // 基准的选择是这套算法的关键。有 provider 回报的真实输入 token 时，
            // 以它为基准、只估算它之后新增的消息；没有任何可信基准时才纯估算。
            // 这与 pi 的 estimateContextTokens 一致（compaction.ts:196）——
            // 真实用量里已经包含了系统提示与工具 schema 的开销，
            // 拿它当基准比逐项估算准一个量级。
            //
            // **压缩之后必须把基准作废**：那个数是压缩前测的，
            // 用它加上压缩后的历史会得出一个偏大的假数字。
            //
            // 系统提示词在这里解析一次，供本轮的**统计与请求**共用：
            // 两处各解析一次会让统计的数字与实际发出的内容对不上，
            // 而那正是用户拿来判断"还能聊多久"的依据。
            string? systemPrompt;
            {
                var tools = await _dispatcher
                    .GetToolsAsync(cancellationToken).ConfigureAwait(false);

                // 每轮解析而不是缓存在字段里：分节内容依赖工具集，
                // 而工具集可能在回合之间变化（MCP 连接、内核替换）。
                // 缓存它会让提示里写着"有 5 个工具的纪律"，实际只声明了 3 个。
                systemPrompt = await ResolveSystemPromptAsync(tools, cancellationToken)
                    .ConfigureAwait(false);

                var breakdown = ContextBreakdown.Measure(
                    systemPrompt, tools, contextMessageCount == 0 ? baseline :
                        baseline.Concat(new[] { new AgentMessage(AgentRole.User, userContext!), new AgentMessage(AgentRole.User, request.UserInput) }).ToArray());

                // 提示规模变了就作废旧锚点：provider 的 inputTokens 包含
                // 系统提示与工具 schema，两者任一变化都让它不再是同一份测量的基准。
                // 用规模而不是内容做指纹：内容每轮可能微调（时间戳等），
                // 而 token 数变化才是真正影响估算的因素。
                var promptSignature = breakdown.SystemPromptTokens + breakdown.ToolDefinitionTokens;
                if (lastPromptSignature is { } previous && previous != promptSignature)
                    usageAnchor = null;
                lastPromptSignature = promptSignature;

                // 基准只在"它测量的仍是当前历史"时有效。
                // 压缩会替换历史，此前记录的用量对不上新历史。
                int? verified = null;
                var anchor = usageAnchor;
                if (anchor is not null && anchor.StillValid(baseline))
                    verified = anchor.InputTokens;

                // 有基准时：总量 = 基准 + 基准之后新增部分（含本轮用户输入）。
                // 没有基准时：总量 = 三项估算之和。
                int? total;
                if (verified is { } basis && anchor is not null)
                {
                    var trailing = 0;
                    for (var i = anchor.MessageCount; i < baseline.Count; i++)
                        trailing += TokenBudget.Estimate(baseline[i].Content);
                    total = basis + trailing;
                }
                else
                {
                    total = breakdown.TotalTokens;
                }

                yield return new AgentEvent.ContextUsageReported(
                    SystemPromptTokens: breakdown.SystemPromptTokens,
                    ToolDefinitionTokens: breakdown.ToolDefinitionTokens,
                    MessageTokens: breakdown.MessageTokens,
                    EstimatedTotalTokens: total,
                    VerifiedInputTokens: verified,
                    ContextWindowTokens: _limits?.ContextWindowTokens ?? 0);
            }

            // 每轮调用模型前检查预算。压缩失败不中断运行——见类型注释。
            if (_limits is not null && _compactor is not null)
            {
                var compaction = await TryCompactAsync(baseline, cancellationToken, temporaryTokens: temporaryTokens)
                    .ConfigureAwait(false);
                if (compaction.Event is not null) yield return compaction.Event;

                if (compaction.Replaced is { } replaced)
                {
                    baseline = replaced;
                    // **压缩后必须作废锚点**：它测的是压缩前的旧历史。
                    // 留着它会把一个高出几倍的虚数当成"当前占用"。
                    usageAnchor = null;
                    // 只替换前缀：[基线转换后...] + [本轮用户输入 ... 尾部追加]
                    // 尾部（循环内产生的 assistant/tool 交互）原样保留，
                    // 它们是当前工作上下文，且必须成对存在。
                    var rebuilt = BuildHistory(baseline, request.UserInput, userContext);
                    rebuilt.AddRange(history.Skip(tailStart));
                    history = rebuilt;
                    tailStart = baseline.Count + 1 + contextMessageCount;
                }
            }
            // 聚合本轮流式输出：文本直接投影，函数调用按 ID 收集完整参数。
            var text = new StringBuilder();
            var calls = new List<PendingCall>();
            // 某些 provider（如 DeepSeek 思考模式）要求带工具调用的 assistant 消息
            // 回传思考内容，否则请求被拒。字段名由连接器翻译，本层只用中性键。
            var reasoning = new StringBuilder();
            var fragmentCount = new Dictionary<string, int>(StringComparer.Ordinal);

            // 本轮 provider 回报的用量。可能为 null（端点不报，或流在回报前失败）。
            UsageDetails? lastUsage = null;

            // 本次请求用的历史快照。用量锚点要记"发出去的那份提示"的规模，
            // 而不是本轮结束后的历史——那时已经追加了 assistant 回复与工具结果。
            var requestBaseline = baseline;

            // 工具声明是运行时对连接器的正式输出，不是循环拼的提示文本。
            var chatOptions = new ChatOptions().Attach(await _dispatcher.GetToolsAsync(cancellationToken).ConfigureAwait(false));

            // 推理档位：翻译层读的是这个中性键，见 ReasoningEffort 属性上的说明。
            // **只在非空时写**：写了 null 会让 AdditionalProperties 里多一个空值，
            // 而各协议的 ReadReasoningEffort 会把 null 当成"宿主明确要求不设"——
            // 那是我们没表达过的意图。
            if (!string.IsNullOrWhiteSpace(ReasoningEffort))
            {
                chatOptions.AdditionalProperties ??= [];
                chatOptions.AdditionalProperties[AgentPropertyKeys.ReasoningEffort] = ReasoningEffort;
            }

            // L1 偏好注入：**每轮取一次快照**，整轮使用它。
            // 运行中撤销不影响当前轮——已发送给模型的内容无法撤回。
            // 顺序是「系统提示 → 偏好 → 历史」：见 BuildRequestMessages。
            //
            // **重试时也复用这一份**，不重新构建。两个理由：
            // <list type="number">
            // <item>时间读数若在重试间更新，模型会看到"同一句话问了三次、时间在跳"，
            // 而它无法分辨那是重试还是用户真的又问了一遍。</item>
            // <item>重试的语义是"重发同一次询问"。请求内容变了就不叫重试了，
            // 那会让"失败后重发"与"重新提问"混成同一件事。</item>
            // </list>
            // 代价是：退避等了 10 秒之后，读数仍停在第一次尝试的时刻。
            // 这是可接受的——那 10 秒对"用户是刚回复还是隔了一小时"的判断没有影响。
            var requestHistory = BuildRequestMessages(
                systemPrompt,
                AppendRepeatReminders(
                    AppendSkillCatalog(
                        AppendDirectoryContext(
                        AppendTimeContext(
                            await WithMemoryAsync(history, cancellationToken).ConfigureAwait(false))))));

            // **重试边界**：一次 "尝试" 覆盖"建流 + 读完整条流"。
            // 可重试的失败两种形态都会出现，而且**前者比后者常见**：
            // HttpClientChatClient 是 async 迭代器，状态码检查发生在第一次
            // MoveNext 里——所以 429/503 是在"读流的第一帧"抛的，不是建流时。
            // 因此只重试建流失败是不够的。
            //
            // 上一版把 GetAsyncEnumerator 放在 try 之外：首次请求若在那里抛，
            // 异常会直接冲出整个迭代器，宿主看到的是裸异常而不是
            // RunFinished(Failed)——连诊断都没有。这是顺带修掉的真实缺陷。
            var retryCount = 0;

            // 溢出恢复后要**跳过本轮的剩余处理**、直接进下一轮。
            // 用标志而不是 continue：continue 只跳内层 while，
            // 而 break 出 while 后会继续执行本轮的"纯文本完成"分支——
            // 两者都会让"重试"变成"结束"。实测踩到过。
            var restartRound = false;

            while (true)
            {
                Exception? startupError = null;
                ContextOverflowException? startupOverflow = null;
                IAsyncEnumerator<ChatResponseUpdate>? stream = null;

                try
                {
                    stream = _client
                        .GetStreamingResponseAsync(requestHistory, chatOptions, cancellationToken)
                        .GetAsyncEnumerator(cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // **catch 里不能 yield**（C# 硬约束）：只记状态，出了 catch 再处理。
                    startupError = new OperationCanceledException();
                }
                catch (ContextOverflowException overflow)
                {
                    startupOverflow = overflow;
                }
                catch (Exception ex)
                {
                    startupError = ex;
                }

                if (startupOverflow is not null)
                {
                    // 溢出不是"等一会儿就好"，它有自己的恢复路径（压缩）。
                    // 这里不重试：同样的输入会撞同样的墙。
                    yield return await FinishAsync(
                        AgentRunOutcome.Failed,
                        $"上下文超出模型窗口：{startupOverflow.Message}",
                        cancellationToken).ConfigureAwait(false);
                    yield break;
                }

                if (startupError is OperationCanceledException)
                {
                    yield return await FinishAsync(
                        AgentRunOutcome.Cancelled, "模型调用被取消。", cancellationToken).ConfigureAwait(false);
                    yield break;
                }

                if (startupError is not null)
                {
                    // 还没产出任何东西，重试是安全的。
                    var decided = await TryRetryAsync(
                        startupError, producedAnything: false, retryCount, cancellationToken)
                        .ConfigureAwait(false);

                    if (decided.Event is not null) yield return decided.Event;

                    if (decided.Retry)
                    {
                        retryCount = decided.Attempt;
                        continue;
                    }

                    yield return await FinishAsync(
                        AgentRunOutcome.Failed, DescribeStreamFailure(startupError), cancellationToken)
                        .ConfigureAwait(false);
                    yield break;
                }

                // 本次尝试是否已向宿主产出过增量。**一旦为 true 就不能重试**：
                // 那些增量已经 yield 出去，重发会让用户看到重复内容。
                var producedInAttempt = false;

                // 流中途失败且决定重发：读完释放后回到外层重试。
                var restartStream = false;

                try
                {
                    while (true)
                    {
                        bool moved;
                        string? streamFailure = null;
                        ContextOverflowException? overflowFailure = null;
                        Exception? streamError = null;
                        var cancelled = false;
                        try { moved = await stream!.MoveNextAsync(); }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                        {
                            moved = false;
                            cancelled = true;
                        }
                        catch (ContextOverflowException overflow)
                        {
                            // 溢出单独处理：它是最有希望自动恢复的一类失败。
                            // 不走 streamFailure——那条路会以 Failed 结束整轮。
                            moved = false;
                            overflowFailure = overflow;
                        }
                        catch (Exception ex)
                        {
                            moved = false;
                            streamError = ex;
                            streamFailure = DescribeStreamFailure(ex);
                        }

                        // 取消与失败必须先处理：此时 Current 不可访问。
                        if (cancelled)
                        {
                            yield return await FinishAsync(AgentRunOutcome.Cancelled, "模型调用被取消。", cancellationToken).ConfigureAwait(false);
                            yield break;
                        }

                        // 溢出恢复：强制压一次 → 重发同一请求。
                        if (overflowFailure is not null)
                        {
                            var recovered = await TryOverflowRecoveryAsync(
                                overflowFailure, baseline, cancellationToken, overflowRecoveryUsed, temporaryTokens)
                                .ConfigureAwait(false);

                            if (recovered.Event is not null) yield return recovered.Event;

                            if (recovered.Replaced is { } shrunk)
                            {
                                // 压缩有进展：重建历史后**重新进入同一个 round**。
                                // 不消耗轮次预算：这次模型调用根本没成功。
                                //
                                // **必须 break 出内层 while，不能 continue。**
                                // continue 会重新进 while(true) 取同一个已耗尽的枚举器，
                                // 下一次 MoveNext 返回 false（不是抛），于是循环正常结束、
                                // 整轮报 Completed——看起来像"只调一次就成功"。
                                // 这个坑实测踩到过，日志里表现为"重试只发生了一次"。
                                overflowRecoveryUsed = true;
                                baseline = shrunk;
                                var rebuilt = BuildHistory(baseline, request.UserInput, userContext);
                                rebuilt.AddRange(history.Skip(tailStart));
                                history = rebuilt;
                                tailStart = baseline.Count + 1 + contextMessageCount;
                                round--;
                                restartRound = true;
                                break;
                            }

                            // 压不动（没东西可压 / 压缩失败 / 已经试过）→ 报**原始 provider 错误**。
                            //
                            // 不报"压缩失败"：真实原因是上下文超限，压缩只是我们尝试的手段。
                            // 隐瞒原始错误会让用户从"改配置/清理会话"退化成"猜发生了什么"。
                            yield return await FinishAsync(
                                AgentRunOutcome.Failed,
                                recovered.FailureMessage,
                                cancellationToken).ConfigureAwait(false);
                            yield break;
                        }

                        if (streamFailure is not null)
                        {
                            // 流中途失败：只有**没交付过任何增量**才可重发。
                            var decided = await TryRetryAsync(
                                streamError!, producedInAttempt, retryCount, cancellationToken)
                                .ConfigureAwait(false);

                            if (decided.Event is not null) yield return decided.Event;

                            if (decided.Retry)
                            {
                                retryCount = decided.Attempt;
                                restartStream = true;
                                break;
                            }

                            yield return await FinishAsync(
                                AgentRunOutcome.Failed, streamFailure, cancellationToken).ConfigureAwait(false);
                            yield break;
                        }

                        if (!moved) break;

                        if (stream!.Current.AdditionalProperties is { } updateProps
                            && updateProps.TryGetValue(AgentPropertyKeys.Reasoning, out var reasoningValue)
                            && reasoningValue?.ToString() is { Length: > 0 } reasoningText)
                        {
                            reasoning.Append(reasoningText);

                            // 同时作为事件产出：否则推理内容只进历史、宿主拿不到实时流，
                            // UI 只能在会话恢复时补显示（这是此前如实记录的能力缺口）。
                            //
                            // **每段是增量而非累计**：Dougong.Ai 的格式层挂上 reasoning 后
                            // 立刻清空缓冲区（见 WithReasoning），所以这里直接转发即可，
                            // 不需要与 reasoning.ToString() 做差。
                            //
                            // 一旦交付就锁死重试：没有撤回事件。
                            producedInAttempt = true;
                            yield return new AgentEvent.ReasoningDelta(reasoningText);
                        }

                        foreach (var content in stream!.Current.Contents)
                        {
                            switch (content)
                            {
                                // provider 回报的用量。流式中它可能出现在任意一帧，
                                // 也可能一帧都没有（不少端点只在最后一帧给）。
                                // 这里只收集，发事件延后到流结束——那时才确定本轮真的成功。
                                case UsageContent usageContent:
                                    lastUsage = usageContent.Details;
                                    break;

                                case TextContent textContent when !string.IsNullOrEmpty(textContent.Text):
                                    text.Append(textContent.Text);
                                    // 同上：文本已交付，重发会造成重复。
                                    producedInAttempt = true;
                                    yield return new AgentEvent.TextDelta(textContent.Text);
                                    break;

                                case FunctionCallContent functionCall:
                                    // 参数分片的真相：provider（GLM/Anthropic）逐段给出
                                    // input_json_delta.partial_json，是字节片段而非解析后的字典。
                                    // M.E.AI 的 Arguments 是已解析字典，取不到原始片段，
                                    // 因此这里保留"最近一次完整字典快照"的序列化原文，
                                    // 并在派发前重新解析——语义等价于拼接后解析。
                                    var id = functionCall.CallId;
                                    // A wire mapping error must not become an empty no-argument call.
                                    if (string.IsNullOrEmpty(id) || functionCall.Exception is not null)
                                    {
                                        calls.Add(new PendingCall(id ?? string.Empty, functionCall.Name,
                                            [], IsMalformed: true, Fragments: null));
                                        break;
                                    }

                                    fragmentCount[id] = fragmentCount.GetValueOrDefault(id) + 1;
                                    var fragment = functionCall.Arguments is null
                                        ? null
                                        : JsonSerializer.Serialize(functionCall.Arguments);
                                    var existing = calls.FindIndex(c => c.Id == id);
                                    if (existing < 0)
                                    {
                                        calls.Add(new PendingCall(id, functionCall.Name,
                                            functionCall.Arguments is null
                                                ? []
                                                : new Dictionary<string, object?>(functionCall.Arguments),
                                            IsMalformed: false,
                                            Fragments: fragment ?? "{}"));
                                    }
                                    else
                                    {
                                        var merged = new Dictionary<string, object?>(calls[existing].Arguments);
                                        if (functionCall.Arguments is not null)
                                            foreach (var pair in functionCall.Arguments)
                                                if (merged.TryGetValue(pair.Key, out var previous)
                                                    && !Equals(previous, pair.Value))
                                                {
                                                    // 同一键被赋予不同值：冲突而不是分片。
                                                    calls[existing] = calls[existing] with { IsMalformed = true };
                                                }
                                                else
                                                {
                                                    merged[pair.Key] = pair.Value;
                                                }

                                        calls[existing] = calls[existing] with
                                        {
                                            Arguments = merged,
                                            Fragments = fragment ?? calls[existing].Fragments,
                                        };
                                    }

                                    break;
                            }
                        }
                    }
                }
                finally
                {
                    // 显式释放：重试要先关掉这条流再建下一条。
                    // 释放失败不改变结论（本轮成败已由上面的分支决定）。
                    try { await stream!.DisposeAsync().ConfigureAwait(false); }
                    catch { /* 连接池会自行回收 */ }
                }

                // 流中途失败且已决定重发：回到外层重建枚举器。
                // **请求内容不变**——重试的是同一次询问，不是新的问题。
                if (restartStream) continue;

                // 溢出恢复或正常完成：都跳出重试循环。
                // 溢出的情况由 restartRound 在循环外决定是否重跑本 round。
                break;
            }

            // 溢出恢复：本轮没产生任何模型输出，直接进下一轮（同一 round）。
            // 必须在这里检查，不能让控制流落到下面的"纯文本完成"分支——
            // 那会把一次重试变成一次正常结束。实测踩到过。
            if (restartRound) continue;


            // ── 用量与锚点 ────────────────────────────────────────
            // 放在这里（流已正常结束、溢出重试已排除）的理由：
            // 只有这一轮真的拿到了模型输出，用量才是这一轮的。
            // 溢出重试走了 continue，那时不该发——它不是一次成功调用。
            //
            // **用 usage 更新锚点**：下一轮上下文估算以它为基准。
            // 这是精度来源——provider 的输入 token 已含系统提示与工具 schema，
            // 比纯字符估算准一个量级。
            if (lastUsage is { } usage)
            {
                yield return new AgentEvent.UsageReported(
                    InputTokens: (int?)usage.InputTokenCount,
                    OutputTokens: (int?)usage.OutputTokenCount,
                    CacheReadTokens: (int?)usage.CachedInputTokenCount,
                    // M.E.AI 的 UsageDetails 没有独立的 cacheWrite，只有 AdditionalCounts。
                    // 拿不到就是 null——**不填 0**，0 会被当成"确实没有缓存写入"。
                    CacheWriteTokens: null,
                    TotalTokens: (int?)usage.TotalTokenCount);

                // 锚点记录的是"发出去的那份提示"的规模。它对应的是本轮请求
                // 而不是本轮结束后的历史，所以用请求时的历史条数。
                if (usage.InputTokenCount is { } inputTokens and > 0)
                    usageAnchor = UsageAnchor.Capture((int)inputTokens, requestBaseline);
            }

            if (calls.Count == 0)
            {
                // 纯文本轮次才单独补 assistant 消息。
                // 有工具调用时，文本必须与 tool_calls 合进同一条 assistant 消息：
                // 分开写会得到两条相邻的 assistant 消息，思考模式的 provider
                // 会认为带 tool_calls 的那条缺少思考内容而拒掉整轮（实测 400）。
                if (text.Length > 0)
                {
                    history.Add(new ChatMessage(ChatRole.Assistant, text.ToString())
                    {
                        AdditionalProperties = reasoning.Length > 0
                            ? new AdditionalPropertiesDictionary { [AgentPropertyKeys.Reasoning] = reasoning.ToString() }
                            : null,
                    });
                }

                // 纯文本轮次同样要提交模型响应：否则助手回复从不入库，
                // 会话恢复时只剩用户消息，模型不记得自己说过什么。
                // 这是真实缺陷——它只在"恢复一个纯对话会话"时暴露，
                // 因为带工具的轮次本来就会在下面提交。
                var plainResponse = JsonSerializer.Serialize(new
                {
                    text = text.ToString(),
                    reasoning = reasoning.ToString(),
                    calls = Array.Empty<object>(),
                });
                if (await CommitOrNullAsync(
                        StoreRecordKind.ModelResponse, ToElement(plainResponse), cancellationToken)
                        is { } plainFailure)
                {
                    yield return plainFailure;
                    yield break;
                }

                yield return await FinishAsync(AgentRunOutcome.Completed, null, cancellationToken).ConfigureAwait(false);
                yield break;
            }

            // 先整体校验调用集，任一无效则整轮不执行。
            var invalid = calls.FirstOrDefault(c => c.IsMalformed);
            if (invalid is not null)
            {
                foreach (var call in calls)
                {
                    var rejected = new ToolDispatchResult(
                        call.Id, call.ToolId, ToolCallOutcome.RejectedInvalidArguments,
                        Diagnostic: "调用 ID 缺失或参数不完整。");
                    yield return new AgentEvent.ToolCallCompleted(rejected);
                }

                yield return await FinishAsync(
                    AgentRunOutcome.InvalidModelResponse, "模型响应包含无效调用。", cancellationToken).ConfigureAwait(false);
                yield break;
            }

            // 同一 ID 出现多次是分片累积，不算重复；
            // 重复指同一 ID 携带了相同参数键的第二个独立片段，这里以“参数键冲突”识别。
            var duplicate = calls
                .GroupBy(c => c.Id, StringComparer.Ordinal)
                .FirstOrDefault(g => g.Count() > 1);
            if (duplicate is not null)
            {
                foreach (var call in calls)
                {
                    yield return new AgentEvent.ToolCallCompleted(new ToolDispatchResult(
                        call.Id, call.ToolId, ToolCallOutcome.RejectedDuplicateInvocation,
                        Diagnostic: "本轮存在重复调用 ID。"));
                }

                yield return await FinishAsync(
                    AgentRunOutcome.InvalidModelResponse, "模型响应包含重复调用 ID。", cancellationToken).ConfigureAwait(false);
                yield break;
            }

            // **计划模式下只放行计划工具与只读工具**。
            //
            // 这一条与"提交后停下"是两件事：那条管本轮的终点，这条管本轮做了什么。
            // 少了这一条，模型可以先 edit_file 再提交计划——而那时用户的审阅
            // 已经没有意义了（改动已经发生）。
            //
            // 只读工具必须放行：计划要"看"才能写，禁止读会让模型只能凭猜。
            //
            // **判据是白名单，不是 DescribePermission**——这一点原有注释写反了。
            // 运行时拿不到工具实例（`IDispatcherAccessor.GetToolsAsync` 只给
            // `ToolDescriptor`，不含权限描述），所以"按工具自述的权限判"在当前
            // 架构下做不到。
            //
            // 代价是：**新增只读工具要记得登记**，而漏登记不会报错——
            // 症状是那个工具在计划模式下一律被拒。这一条由
            // `plan-mode-whitelist-matches-real-tools` 检查兜住（它把白名单
            // 与 dispatcher 里实际注册的只读工具对账）。
            if (PlanMode is { IsActive: true })
            {
                var forbidden = calls
                    .Where(c => !PlanModePolicy.IsAllowed(c.ToolId))
                    .ToList();

                if (forbidden.Count > 0)
                {
                    foreach (var call in calls)
                    {
                        var rejected = new ToolDispatchResult(
                            call.Id, call.ToolId, ToolCallOutcome.RejectedNotApproved,
                            Diagnostic: forbidden.Contains(call)
                                ? $"计划模式下不允许执行 {call.ToolId}——先提交计划等用户审阅。"
                                : "本轮因包含非只读调用而未执行。");

                        yield return new AgentEvent.ToolCallCompleted(rejected);
                    }

                    yield return await FinishAsync(
                        AgentRunOutcome.PlanAwaitingReview,
                        "计划模式下拒绝执行非只读工具；请先提交计划。",
                        cancellationToken).ConfigureAwait(false);
                    yield break;
                }
            }

            // 屏障 2：完整模型响应（含工具调用请求）必须在任何派发之前提交。
            // 这是"先提交调用意图、再产生副作用"的核心。
            // 参数必须入库：只记 id 与工具名的话，恢复出的历史无法重新表达调用，
            // resume 之后的第一轮请求就会缺参数。
            var responsePayload = JsonSerializer.Serialize(new
            {
                text = text.ToString(),
                reasoning = reasoning.ToString(),
                calls = calls.Select(c => new
                {
                    id = c.Id,
                    tool = c.ToolId,
                    arguments = ParseArguments(c),
                }),
            });
            if (await CommitOrNullAsync(StoreRecordKind.ModelResponse, ToElement(responsePayload), cancellationToken)
                    is { } responseFailure)
            {
                yield return responseFailure;
                yield break;
            }

            var toolResults = new List<(string Id, string ToolId, ToolDispatchResult Result)>();
            // 取一次工具描述符快照：开始记录要写入"是否有不可撤销副作用"。
            // 用快照而不是每次查询，避免循环内工具被注销导致前后不一致。
            var toolDescriptors =
                (await _dispatcher.GetToolsAsync(cancellationToken).ConfigureAwait(false))
                    .ToDictionary(t => t.Id, StringComparer.Ordinal);

            foreach (var call in calls)
            {
                // 用累积片段的原文重新解析，而不是直接序列化字典：
                // 这样能真实反映 provider 给出的 JSON（含嵌套、数组、数字精度）。
                var args = ParseArguments(call);

                yield return new AgentEvent.ToolCallRequested(call.Id, call.ToolId, args);

                // 重复检测：**在派发之前**记一次。时机不重要（我们不阻止），
                // 但放在这里能保证"模型请求过的调用"与"检测到的调用"一一对应，
                // 而不是被派发失败（未注册、参数非法）过滤掉一部分。
                if (RepeatDetection?.Observe(call.ToolId, args) is { } reminder)
                    _pendingReminders.Add(reminder.Render());

                // 屏障 3：工具开始记录必须落盘，才允许执行（可能产生副作用）。
                // 参数必须入库：恢复时若只有 id+tool，宿主连"当时要做什么"都不知道，
                // 无法对账未知结果，更无法判断能否安全重试（G10）。
                // 记录"这次调用是否可能有不可撤销副作用"：
                // 恢复时若发现无终态，宿主据此判断能否安全重试。
                // 工具可能在派发前被注销，取不到描述符时保守按 true 记。
                var mayHaveEffects = toolDescriptors.TryGetValue(call.ToolId, out var descriptor)
                    ? descriptor.MayHaveIrreversibleEffects
                    : true;   // 取不到描述符（工具已注销）时保守按"有副作用"记

                var startedPayload = JsonSerializer.Serialize(new
                {
                    id = call.Id,
                    tool = call.ToolId,
                    arguments = args.GetRawText(),
                    mayHaveIrreversibleEffects = mayHaveEffects,
                });
                if (await CommitOrNullAsync(StoreRecordKind.ToolCallStarted, ToElement(startedPayload), cancellationToken)
                        is { } startedFailure)
                {
                    // 未提交则绝不执行；该调用保持"未开始"语义。
                    yield return startedFailure;
                    yield break;
                }

                var invocation = new ToolInvocation(call.Id, call.ToolId, args);
                var result = await _dispatcher.DispatchAsync(invocation, cancellationToken);

                // 屏障 4：终态也要提交，否则恢复时无法判断副作用是否发生。
                // 结果内容同样入库：恢复出的 tool 消息必须有内容，
                // 空内容会让模型以为工具什么也没做。
                var completedPayload = JsonSerializer.Serialize(new
                {
                    id = call.Id,
                    tool = call.ToolId,
                    outcome = result.Outcome.ToString(),
                    diagnostic = result.Diagnostic,
                    content = result.Result?.Content.ValueKind is JsonValueKind.Undefined or null
                        ? null
                        : result.Result.Content.GetRawText(),
                });
                if (await CommitOrNullAsync(StoreRecordKind.ToolCallCompleted, ToElement(completedPayload), cancellationToken)
                        is { } completedFailure)
                {
                    yield return new AgentEvent.ToolCallCompleted(result);
                    yield return completedFailure;
                    yield break;
                }

                yield return new AgentEvent.ToolCallCompleted(result);

                // 计划工具成功执行 → 投影为 PlanUpdated。
                // 只在成功时发：失败的计划更新不该被当真，否则 UI 会显示
                // 一份"模型以为成功但实际被拒"的计划。
                if (result.Outcome == ToolCallOutcome.Succeeded
                    && TryReadPlan(result, out var plan))
                {
                    yield return new AgentEvent.PlanUpdated(plan);
                }

                toolResults.Add((call.Id, call.ToolId, result));
            }

            if (cancellationToken.IsCancellationRequested)
            {
                yield return await FinishAsync(AgentRunOutcome.Cancelled, null, cancellationToken).ConfigureAwait(false);
                yield break;
            }

            // 回填必须符合协议：assistant 消息携带 tool_calls，每条 tool 结果带 tool_call_id。
            // 早期实现把结果压成一条普通 Tool 文本，缺 tool_call_id 会被 provider 拒绝（422）。
            foreach (var truncation in await AppendToolExchangeAsync(
                history, calls, toolResults, text.ToString(), reasoning.ToString(),
                cancellationToken).ConfigureAwait(false))
            {
                // 截断不是错误，但必须让宿主知道模型看到的是裁过的内容。
                yield return truncation;
            }
        }

        yield return await FinishAsync(AgentRunOutcome.ToolRoundLimitReached, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 若有注入器，把启用中的偏好拼成一条 system 消息放在最前。
    /// </summary>
    /// <remarks>
    /// **拼在最前**：偏好是背景资料，不应插在对话中间打断上下文连续性。
    /// <para>
    /// 注入失败（存储读不到等）**不阻断本轮**：记忆是增强，不是必需品。
    /// 但失败必须有痕迹——静默丢偏好会让用户以为它生效了。
    /// </para>
    /// </remarks>
    private async ValueTask<List<ChatMessage>> WithMemoryAsync(
        List<ChatMessage> history, CancellationToken cancellationToken)
    {
        if (Memory is null) return history;

        IReadOnlyList<MemoryArtifact> snapshot;
        try
        {
            snapshot = await Memory.SnapshotAsync(MemoryWorkspace, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // 读不到偏好时按"没有偏好"继续，不中断会话。
            return history;
        }

        var prompt = MemoryPrompt.Compose(snapshot, out _);
        if (prompt is null) return history;

        var withMemory = new List<ChatMessage>(history.Count + 1)
        {
            new(ChatRole.System, prompt),
        };
        withMemory.AddRange(history);
        return withMemory;
    }

    /// <summary>
    /// 从工具结果里读出计划条目。只认 <see cref="PlanTool.ToolId"/> 的成功结果。
    /// </summary>
    /// <remarks>
    /// 解析失败返回 false 而**不抛异常**：计划是展示用的附加信息，
    /// 它坏掉不该让整轮运行失败。但如果静默丢弃，用户会以为"模型没有计划"——
    /// 所以调用方应当在 false 时不发事件（当前行为），而不是发一个空计划。
    /// </remarks>
    private static bool TryReadPlan(ToolDispatchResult result, out IReadOnlyList<PlanEntry> entries)
    {
        entries = [];

        if (!string.Equals(result.ToolId, PlanTool.ToolId, StringComparison.Ordinal))
            return false;
        if (result.Result is not { } value) return false;
        if (value.Content.ValueKind is not JsonValueKind.Object) return false;
        if (!value.Content.TryGetProperty("ok", out var ok) || ok.ValueKind is not JsonValueKind.True)
            return false;
        if (!value.Content.TryGetProperty("entries", out var array)
            || array.ValueKind is not JsonValueKind.Array)
            return false;

        var parsed = new List<PlanEntry>(array.GetArrayLength());
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind is not JsonValueKind.Object) continue;
            var content = item.TryGetProperty("content", out var c) ? c.GetString() : null;
            var status = item.TryGetProperty("status", out var s) ? s.GetString() : null;
            var priority = item.TryGetProperty("priority", out var p) ? p.GetString() : null;
            if (string.IsNullOrWhiteSpace(content) || string.IsNullOrWhiteSpace(status)) continue;

            parsed.Add(new PlanEntry(content!, priority ?? string.Empty, status!));
        }

        entries = parsed;
        return true;
    }

    /// <summary>
    /// 按协议回填工具交互：先补一条携带 tool_calls 的 assistant 消息，
    /// 再为每个调用追加带 tool_call_id 的 tool 消息。
    /// </summary>
    /// <returns>发生截断的工具结果列表；无截断时为空。</returns>
    private async ValueTask<List<AgentEvent.ToolResultTruncated>> AppendToolExchangeAsync(
        List<ChatMessage> history,
        IReadOnlyList<PendingCall> calls,
        IReadOnlyList<(string Id, string ToolId, ToolDispatchResult Result)> results,
        string text,
        string reasoning,
        CancellationToken cancellationToken)
    {
        var truncations = new List<AgentEvent.ToolResultTruncated>();
        var toolCalls = new List<AIContent>();
        foreach (var call in calls)
        {
            toolCalls.Add(new FunctionCallContent(
                call.Id,
                call.ToolId,
                ParseArguments(call) is var element && element.ValueKind is JsonValueKind.Object
                    ? element.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone())
                    : null));
        }

        // 本轮的文本与 tool_calls 必须是同一条 assistant 消息：
        // 拆成两条会让带 tool_calls 的那条失去上下文的连续性，
        // 思考模式的 provider 会因此拒掉整轮请求。
        if (text.Length > 0) toolCalls.Insert(0, new TextContent(text));

        history.Add(new ChatMessage(ChatRole.Assistant, toolCalls)
        {
            AdditionalProperties = reasoning.Length > 0
                ? new AdditionalPropertiesDictionary { [AgentPropertyKeys.Reasoning] = reasoning }
                : null,
        });

        foreach (var (id, toolId, result) in results)
        {
            var raw = result.Result?.Content.ValueKind is JsonValueKind.Undefined or null
                ? JsonSerializer.Serialize(new { outcome = result.Outcome.ToString(), diagnostic = result.Diagnostic })
                : result.Result.Content.GetRawText();

            // 只在这里裁剪：这是"即将进入模型上下文"的唯一位置。
            // 会话日志在上面的提交记录里已写入完整原文，恢复会话时也用完整原文，
            // 所以裁剪不影响数据完整性。
            //
            // **先落盘再裁剪**：标记里要写进取回路径，所以必须知道路径才拼标记。
            // 落盘失败时 spillPath 为 null，标记只报省略多少——那仍然是诚实的，
            // 只是少了取回能力。
            string? spillPath = null;
            if (Spill is not null && raw.Length > ToolResultLimits.MaxContextChars)
            {
                spillPath = await Spill.WriteAsync(toolId, raw, cancellationToken)
                    .ConfigureAwait(false);
            }

            var content = ToolResultLimits.Clamp(raw, out var truncated, spillPath);

            if (truncated)
            {
                truncations.Add(new AgentEvent.ToolResultTruncated(
                    id, toolId, raw.Length, content.Length));
            }

            history.Add(new ChatMessage(ChatRole.Tool, content)
            {
                // TextContent 必须在 Contents 里：ChatMessage.Text 由 Contents 派生，
                // 只放 FunctionResultContent 会让 Text 变空，三种协议拿到的工具结果都是空字符串。
                Contents = [new TextContent(content), new FunctionResultContent(id, content)],
                AdditionalProperties = new AdditionalPropertiesDictionary
                {
                    ["tool_call_id"] = id,
                    ["name"] = toolId,
                },
            });
        }

        return truncations;
    }

    /// <summary>
    /// 运行终止的统一出口：先提交终态记录，再返回事件。
    /// </summary>
    /// <remarks>
    /// 收口到一个方法而不是在每个 <c>yield break</c> 前各写一遍：
    /// 终止点有七处（完成、取消、流中断、两种无效响应、轮次上限），
    /// 逐处插入容易漏，漏掉的那一处会让恢复时看不出这个 turn 是否正常结束。
    /// <para>
    /// 提交失败不改变已经发生的事实：仍要发出 <see cref="AgentEvent.RunFinished"/>，
    /// 否则调用方会以为运行还在继续。失败原因并入诊断。
    /// </para>
    /// </remarks>
    private async ValueTask<AgentEvent.RunFinished> FinishAsync(
        AgentRunOutcome outcome, string? diagnostic, CancellationToken cancellationToken)
    {
        if (_store is null) return new AgentEvent.RunFinished(outcome, diagnostic);

        var payload = JsonSerializer.SerializeToElement(new
        {
            outcome = outcome.ToString(),
            diagnostic,
        });

        try
        {
            await _store.CommitAsync(
                new StoreRecord(0, StoreRecordKind.RunFinished, payload),
                cancellationToken).ConfigureAwait(false);
            return new AgentEvent.RunFinished(outcome, diagnostic);
        }
        catch (Exception ex)
        {
            var combined = diagnostic is null
                ? $"运行终态提交失败：{ex.Message}"
                : $"{diagnostic} | 运行终态提交失败：{ex.Message}";
            return new AgentEvent.RunFinished(outcome, combined);
        }
    }

    /// <summary>
    /// 提交一条记录。成功返回 null；失败返回应向外发出的终止事件。
    /// 未配置存储时视为"无持久化要求"，直接放行（仅用于对比与测试）。
    /// </summary>
    private async ValueTask<AgentEvent.RunFinished?> CommitOrNullAsync(
        StoreRecordKind kind, JsonElement payload, CancellationToken cancellationToken)
    {
        if (_store is null) return null;

        try
        {
            await _store.CommitAsync(
                new StoreRecord(0, kind, payload),
                cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception ex)
        {
            // 提交失败即停止执行：不继续、不重试、不降级为无持久化模式。
            return new AgentEvent.RunFinished(
                AgentRunOutcome.Failed,
                $"提交失败（{kind}）：{ex.Message}");
        }
    }

    /// <summary>
    /// 把已序列化的 JSON 文本变成独立拥有的元素。
    /// 早期实现用 <c>JsonSerializer.Serialize(string)</c> 再包一层，
    /// 把 JSON 变成字符串字面量存进日志，恢复时必须先解开一层才能读。
    /// 那是双重编码，不是格式设计；这里直接按结构存。
    /// </summary>
    private static JsonElement ToElement(string json) =>
        JsonDocument.Parse(json).RootElement.Clone();

    private static ChatRole ToRole(AgentRole role) => role switch
    {
        AgentRole.System => ChatRole.System,
        AgentRole.Assistant => ChatRole.Assistant,
        AgentRole.Tool => ChatRole.Tool,
        _ => ChatRole.User,
    };

    /// <summary>
    /// 解析本轮的系统提示词：组装器优先，否则用宿主给的整段文本。
    /// </summary>
    /// <remarks>
    /// <b>不缓存</b>：分节内容取决于当前工具集，而工具集可以在一轮之内变化
    /// （MCP 连接成功、内核替换 dispatcher）。缓存会让提示描述的纪律
    /// 与实际声明的工具不一致，而模型无法察觉这种偏差。
    /// <para>
    /// <b>组装失败不阻断本轮</b>：分节是扩展点，第三方实现可能抛异常。
    /// 提示词缺失时模型仍能工作（只是少了纪律），而抛异常会让整轮失败。
    /// 失败时退回 <see cref="SystemPrompt"/>——那至少是宿主明确给的。
    /// </para>
    /// </remarks>
    private async ValueTask<string?> ResolveSystemPromptAsync(
        IReadOnlyList<ToolDescriptor> tools, CancellationToken cancellationToken)
    {
        if (PromptBuilder is null) return SystemPrompt;

        var context = new SystemPromptContext(
            MemoryWorkspace,
            [.. tools.Select(tool => tool.Name)]);

        try
        {
            var built = await PromptBuilder.BuildAsync(context, cancellationToken)
                .ConfigureAwait(false);
            // 组装出空内容（所有分节都不适用）时退回宿主的整段文本：
            // 那是它的显式意图，不该被"分节恰好都不适用"抹掉。
            return string.IsNullOrWhiteSpace(built) ? SystemPrompt : built;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return SystemPrompt;
        }
    }

    /// <summary>用基线历史构造初始请求消息，末尾追加本轮用户输入。</summary>
    /// <remarks>
    /// <b>这里不含系统提示词</b>：系统提示逐轮解析（它依赖工具集），
    /// 而 <c>history</c> 的下标同时被压缩与尾部偏移使用——把系统消息塞进来
    /// 会让那两个下标全部错位。系统提示在发包前拼到最前，
    /// 见 <see cref="BuildRequestMessages"/>。
    /// </remarks>
    private static List<ChatMessage> BuildHistory(
        IReadOnlyList<AgentMessage> baseline, string userInput, string? userContext = null)
    {
        var history = new List<ChatMessage>(baseline.Count + 1);
        foreach (var message in baseline) history.Add(ToChatMessage(message));
        if (!string.IsNullOrWhiteSpace(userContext)) history.Add(new ChatMessage(ChatRole.User, userContext));
        history.Add(new ChatMessage(ChatRole.User, userInput));
        return history;
    }

    /// <summary>
    /// 若有时间上下文且满足最小间隔，在历史末尾追加一条时间读数。
    /// </summary>
    /// <remarks>
    /// <b>放在末尾而不是开头</b>：它是"当前这一刻"的读数，紧跟在本轮用户输入之后
    /// 才符合时间顺序。放开头会让模型以为它是这轮开始前的状态。
    /// <para>
    /// <b>不满足间隔时原样返回</b>，不产出"距上次 unavailable"这类占位——
    /// 那只会占预算而没有信息。
    /// </para>
    /// </remarks>
    /// <summary>
    /// 追加当前工作目录。
    /// </summary>
    /// <remarks>
    /// <b>每轮都注入</b>（不像时间上下文有最小间隔）：目录只在被显式切换时才变，
    /// 而它一变就必须让模型立刻知道——一条过时的目录读数比没有更糟，
    /// 因为它会让模型自信地用错路径。不变时重复注入的代价很小（一行文本）。
    /// </remarks>
    /// <summary>
    /// 追加可用技能目录。
    /// </summary>
    /// <remarks>
    /// <b>只在有技能时注入</b>：目录为空时加一行"（没有技能）"是纯噪音，
    /// 而它每轮都会占一条消息。
    /// <para>
    /// <b>不做"变了才重新注入"的增量</b>：dsh 会对比会话日志里最近一条目录消息、
    /// 只在变化时产出替换。我们每轮重算一遍——扫描是个位数目录、每次读 4 KiB 文件头，
    /// 而多一条几十字节的消息比维护"上次发的是哪一版"便宜得多。
    /// 代价是技能列表不变时每轮多一行文本，写进 D-26 的取舍里。
    /// </para>
    /// </remarks>
    /// <summary>
    /// 追加重复调用提醒。
    /// </summary>
    /// <remarks>
    /// <b>发过就清空</b>：同一条提醒重复出现在后续每一轮里会挤占预算，
    /// 而它的价值只在"下一次决定要不要重复"那一刻。
    /// <para>
    /// <b>以 user 角色注入</b>：与时间、目录同一判据——它是环境读数，
    /// 不是模型该长期遵守的纪律。
    /// </para>
    /// </remarks>
    private List<ChatMessage> AppendRepeatReminders(List<ChatMessage> history)
    {
        if (_pendingReminders.Count == 0) return history;

        var withReminders = new List<ChatMessage>(history.Count + 1);
        withReminders.AddRange(history);
        withReminders.Add(new ChatMessage(
            ChatRole.User, string.Join(Environment.NewLine + Environment.NewLine, _pendingReminders)));

        _pendingReminders.Clear();
        return withReminders;
    }

    private List<ChatMessage> AppendSkillCatalog(List<ChatMessage> history)
    {
        if (Skills is null) return history;

        var catalog = Skills.Discover();
        if (catalog.Skills.Count == 0) return history;

        var withSkills = new List<ChatMessage>(history.Count + 1);
        withSkills.AddRange(history);
        withSkills.Add(new ChatMessage(ChatRole.User, SkillCatalogText.Render(catalog)));
        return withSkills;
    }

    private List<ChatMessage> AppendDirectoryContext(List<ChatMessage> history)
    {
        if (Directory is null) return history;

        var withDirectory = new List<ChatMessage>(history.Count + 1);
        withDirectory.AddRange(history);
        withDirectory.Add(new ChatMessage(ChatRole.User, Directory.DescribeForModel()));
        return withDirectory;
    }

    private List<ChatMessage> AppendTimeContext(List<ChatMessage> history)
    {
        if (Time?.TryRender() is not { } reading) return history;

        var withTime = new List<ChatMessage>(history.Count + 1);
        withTime.AddRange(history);
        // user 角色而不是 system：它是一条**读数**，不是行为纪律。
        // 混进 system 会让模型把它当长期规则，而它每轮都变。
        withTime.Add(new ChatMessage(ChatRole.User, reading));
        return withTime;
    }

    /// <summary>
    /// 把系统提示词与对话历史合成真正要发出的消息列表。
    /// </summary>
    /// <remarks>
    /// <b>顺序固定：系统提示 → 记忆偏好 → 历史。</b>两条系统消息并列是允许的，
    /// 它们职责不同：前者是本次会话的行为纪律，后者是跨会话的用户偏好。
    /// 合并成一条会让"撤销偏好"必须重拼纪律，耦合没有必要。
    /// <para>
    /// <b>此前系统提示从未发出</b>：它只参与 token 统计，实际请求里没有。
    /// 于是报告说"系统提示占 1200 token"，模型却一个字都没看到——
    /// 统计与真实请求对不上，所有行为纪律也就无处落地。
    /// </para>
    /// </remarks>
    /// <summary>
    /// 判断一次失败要不要重试；要的话先等退避时长再返回。
    /// </summary>
    /// <remarks>
    /// <b>判断与等待放在同一个方法</b>：等待是重试的可见代价。拆开的话调用处
    /// 可能判定了要重试却忘了等，然后立刻重发——那对 429 是最坏的做法，
    /// 正好撞在限流窗口上。
    /// <para>
    /// <b><paramref name="producedAnything"/> 为 true 时一律不重试</b>：
    /// 流已经向宿主交付过增量，重发会造成重复内容。放在这里是为了让
    /// "不可重发"成为不需要记住的默认。
    /// </para>
    /// <para>
    /// <b>先返回事件再等</b>：退避最长可能 10 秒，宿主需要立刻知道
    /// "在等什么、等多久"，否则界面看起来是卡死的，用户会去按 Ctrl+C——
    /// 而那正好取消了本来要成功的重试。
    /// </para>
    /// </remarks>
    private async ValueTask<(bool Retry, int Attempt, AgentEvent? Event)> TryRetryAsync(
        Exception error, bool producedAnything, int retryCount, CancellationToken cancellationToken)
    {
        var policy = Retry;
        if (policy is null || policy.MaxRetries <= 0 || producedAnything)
            return (false, retryCount, null);

        if (retryCount >= policy.MaxRetries) return (false, retryCount, null);

        var kind = RetryClassifier.Classify(error, cancellationToken.IsCancellationRequested);
        if (kind is RetryableFailure.None || !policy.RetryableFailures.Contains(kind))
            return (false, retryCount, null);

        var attempt = retryCount + 1;
        var delay = policy.DelayFor(
            attempt, Random.Shared.NextDouble(), RetryClassifier.FindProviderDelay(error));

        var scheduled = new AgentEvent.RetryScheduled(
            Attempt: attempt,
            MaxAttempts: policy.MaxRetries,
            DelayMilliseconds: (int)delay.TotalMilliseconds,
            Reason: kind.ToString(),
            Diagnostic: DescribeStreamFailure(error));

        // 等待可取消：用户按 Ctrl+C 时不该继续睡到点。
        try
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return (false, attempt, scheduled);
        }

        return (true, attempt, scheduled);
    }

    /// <summary>
    /// 把流失败渲染成给人看的一句话。
    /// </summary>
    /// <remarks>
    /// <b>保留内部异常的类型与消息</b>：provider 的原始说明通常在
    /// <c>InnerException</c> 里。只报最外层会让"429 限流"与"连接被拒"
    /// 长得一模一样。
    /// </remarks>
    private static string DescribeStreamFailure(Exception error) =>
        $"模型流中断：{error.Message}"
        + (error.InnerException is { } inner
            ? $" | inner: {inner.GetType().Name}: {inner.Message}"
            : string.Empty);

    private static List<ChatMessage> BuildRequestMessages(
        string? systemPrompt, List<ChatMessage> history)
    {
        if (string.IsNullOrWhiteSpace(systemPrompt)) return history;

        var messages = new List<ChatMessage>(history.Count + 1)
        {
            new(ChatRole.System, systemPrompt),
        };
        messages.AddRange(history);
        return messages;
    }

    /// <summary>
    /// 检查预算并按需压缩。返回替换后的基线与应发出的事件。
    /// </summary>
    /// <remarks>
    /// 三条件都不满足才替换：计划存在、任务跑到 <see cref="CompactionPhase.Completed"/>、
    /// 且 <see cref="CompactionApply.TryApply"/> 成功。任一不满足都保留原历史——
    /// 压缩是优化，不能成为新的失败点。
    /// <para>
    /// 没有 <c>summarize</c> 注入时不压缩：当前的 <see cref="SlidingWindowCompactor"/>
    /// 只负责选区，真正的摘要需要一次模型调用。宁可如实不压，也不假装压过。
    /// </para>
    /// </remarks>
    /// <summary>
    /// 溢出恢复：强制压缩一次，并验证**真的有进展**。
    /// </summary>
    /// <remarks>
    /// <b>与 <see cref="TryCompactAsync"/> 的区别不是"更宽松"，而是判据不同</b>：
    /// 主动压缩只看"要不要压"，溢出恢复必须看"压完是否变小"。压完一样大
    /// 就重发，只会得到同一个溢出错误——那是我在制造死循环。
    /// <para>
    /// <b>用完一次就不再试</b>（<paramref name="alreadyUsed"/>）：压一次还溢出，
    /// 说明这次会话确实装不下，再试只是让用户多等。
    /// </para>
    /// <para>
    /// <b>耗尽时报原始 provider 错误</b>，不报"压缩失败"。压缩是我们尝试的手段，
    /// 超限才是原因；把手段的失败当成原因上报，会让排查方向从"清理会话"
    /// 变成"猜 SDK 出了什么问题"。
    /// </para>
    /// </remarks>
    private async ValueTask<(IReadOnlyList<AgentMessage>? Replaced, AgentEvent? Event, string FailureMessage)>
        TryOverflowRecoveryAsync(
            ContextOverflowException overflow,
            IReadOnlyList<AgentMessage> baseline,
            CancellationToken cancellationToken,
            bool alreadyUsed, int temporaryTokens = 0)
    {
        // 原始错误文本：默认就用它，任何一步失败都以它为最终说明。
        var providerText = overflow.ProviderError is { } original
            ? $"{original.GetType().Name}: {original.Message}"
            : overflow.Message;

        var failureMessage =
            $"上下文超出模型窗口，且压缩未能腾出空间。provider 原始错误：{providerText}";

        // 已经试过一次：不再压，直接把原始错误报上去。
        if (alreadyUsed) return (null, null, failureMessage);

        // 没有压缩能力（未配置 compactor/limits/摘要器）：压不了，只能如实报告。
        if (_compactor is null || _limits is null || _summarize is null)
        {
            return (null, null,
                $"上下文超出模型窗口，且未配置压缩器，无法自动恢复。provider 原始错误：{providerText}");
        }

        var before = TokenBudget.Estimate(baseline);
        // **force: true**——provider 已判定溢出，说明窗口配置不可信。
        // 按那个窗口算阈值会得出"不需要压"，恢复就成了空转。
        var compaction = await TryCompactAsync(baseline, cancellationToken, force: true, temporaryTokens: temporaryTokens)
            .ConfigureAwait(false);

        // 压缩没成功：报原始错误，并带上压缩为何没成功（作为附加信息，不是主因）。
        if (compaction.Replaced is not { } replaced)
        {
            var why = compaction.Event is AgentEvent.ContextCompacted { Diagnostic: { } diagnostic }
                ? $"（压缩未生效：{diagnostic}）"
                : string.Empty;

            return (null, compaction.Event,
                $"上下文超出模型窗口，压缩未生效{why}。provider 原始错误：{providerText}");
        }

        var after = TokenBudget.Estimate(replaced);

        // **必须有可观测的缩减才重试。** 判据用严格小于而不是"小于等于"：
        // 压缩后大小不变说明摘要占掉了被删掉的部分，重发必然同样溢出。
        if (after >= before)
        {
            return (null, compaction.Event,
                $"上下文超出模型窗口，压缩后历史未缩小（{before} → {after} tokens），"
                + $"重试无意义。provider 原始错误：{providerText}");
        }

        return (replaced, compaction.Event, failureMessage);
    }

    private async ValueTask<(IReadOnlyList<AgentMessage>? Replaced, AgentEvent? Event)>
        TryCompactAsync(
            IReadOnlyList<AgentMessage> baseline,
            CancellationToken cancellationToken,
            bool force = false, int temporaryTokens = 0)
    {
        try
        {
            var input = _limits!.ToInput(baseline);
            input = input with { EstimateErrorTokens = checked(input.EstimateErrorTokens + temporaryTokens) };
            var plan = _compactor!.Plan(input, force);
            if (plan is null) return (null, null);

            if (_summarize is null)
            {
                // 只能选区、无法摘要：如实报告"未压缩"，不产出半成品历史。
                return (null, new AgentEvent.ContextCompacted(
                    plan.LastIndex - plan.FirstIndex + 1,
                    plan.EstimatedTokensBefore,
                    plan.EstimatedTokensBefore,
                    Applied: false,
                    Diagnostic: "未配置摘要器，跳过压缩；历史保持不变。"));
            }

            var task = new SummarizingCompactionTask(
                plan, baseline, _summarize, RenderForSummary);

            // 逐阶段推进到终态；中间态可序列化，崩溃后能续跑（由宿主决定是否持久化）。
            var steps = 0;
            while (!task.Checkpoint.IsTerminal && steps++ < 8)
                await task.AdvanceAsync(cancellationToken).ConfigureAwait(false);

            var checkpoint = task.Checkpoint;
            if (checkpoint.Phase != CompactionPhase.Completed)
            {
                return (null, new AgentEvent.ContextCompacted(
                    plan.LastIndex - plan.FirstIndex + 1,
                    plan.EstimatedTokensBefore,
                    plan.EstimatedTokensBefore,
                    Applied: false,
                    Diagnostic: $"压缩未完成（{checkpoint.Phase}）：{checkpoint.FailureReason}"));
            }

            var applied = CompactionApply.TryApply(baseline, checkpoint);
            if (applied is null)
            {
                return (null, new AgentEvent.ContextCompacted(
                    plan.LastIndex - plan.FirstIndex + 1,
                    plan.EstimatedTokensBefore,
                    plan.EstimatedTokensBefore,
                    Applied: false,
                    Diagnostic: "摘要已生成但无法应用（历史已变化）；保留原历史。"));
            }

            return (applied, new AgentEvent.ContextCompacted(
                plan.LastIndex - plan.FirstIndex + 1,
                plan.EstimatedTokensBefore,
                TokenBudget.Estimate(applied),
                Applied: true));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 压缩自身出错不能中断运行：历史不变，任务继续。
            // 估算只做一次：两个参数位置要的是同一个值，原先写了两次
            // `TokenBudget.Estimate(baseline)`，在长历史上是白算一遍全部字符。
            var unchangedTokens = TokenBudget.Estimate(baseline);
            return (null, new AgentEvent.ContextCompacted(
                0, unchangedTokens, unchangedTokens,
                Applied: false, Diagnostic: $"压缩失败：{ex.GetType().Name}: {ex.Message}"));
        }
    }

    /// <summary>把历史渲染成供摘要器阅读的文本；保留工具标识以便摘要说明调用关系。</summary>
    private static string RenderForSummary(IReadOnlyList<AgentMessage> messages)
    {
        var builder = new StringBuilder();
        foreach (var message in messages)
        {
            builder.Append('[').Append(message.Role).Append(']');
            if (message.ToolId is { Length: > 0 } toolId) builder.Append('(').Append(toolId).Append(')');
            builder.Append(' ').AppendLine(message.Content);
        }

        return builder.ToString();
    }

    /// <summary>
    /// 把已提交历史还原成协议消息。
    /// </summary>
    /// <remarks>
    /// 工具交互不能退化成扁平文本：assistant 的 <c>tool_calls</c> 与 tool 的
    /// <c>tool_call_id</c> 是配对的协议结构，缺任一侧 provider 都会拒掉整轮。
    /// 恢复出来的历史必须与运行时写的形状一致，否则"能恢复"只是看起来能。
    /// </remarks>
    private static ChatMessage ToChatMessage(AgentMessage message)
    {
        var role = ToRole(message.Role);

        if (role == ChatRole.Assistant && message.ToolCalls.Count > 0)
        {
            var contents = new List<AIContent>();
            if (message.Content is { Length: > 0 } text) contents.Add(new TextContent(text));
            foreach (var call in message.ToolCalls)
            {
                contents.Add(new FunctionCallContent(
                    call.InvocationId, call.ToolId,
                    call.Arguments.ValueKind is JsonValueKind.Object
                        ? call.Arguments.EnumerateObject()
                            .ToDictionary(p => p.Name, p => (object?)p.Value.Clone())
                        : null));
            }

            return new ChatMessage(role, contents);
        }

        if (role == ChatRole.Tool)
        {
            var properties = new AdditionalPropertiesDictionary { ["name"] = message.ToolId };
            if (message.ToolCallId is { Length: > 0 } callId)
                properties["tool_call_id"] = callId;

            // 恢复/重建历史这条路径同样要裁剪。
            // 第一版只在 AppendToolExchange 裁，这里是**第二条**把工具结果放进
            // 模型历史的路径——恢复一个含大结果的会话，第一轮就把完整原文送进模型，
            // 裁剪形同虚设。两处必须用同一个上限。
            var content = ToolResultLimits.Clamp(message.Content, out _);

            return new ChatMessage(role, content)
            {
                Contents =
                [
                    new TextContent(content),
                    .. message.ToolCallId is { Length: > 0 } id
                        ? new AIContent[] { new FunctionResultContent(id, content) }
                        : [],
                ],
                AdditionalProperties = properties,
            };
        }

        return new ChatMessage(role, message.Content);
    }

    private sealed record PendingCall(
        string Id,
        string ToolId,
        Dictionary<string, object?> Arguments,
        bool IsMalformed,
        string? Fragments);

    /// <summary>
    /// 把累积的片段原文解析为 JsonElement；失败则退回字典序列化。
    /// 片段为 null 表示参数从未到达（应判为不完整）。
    /// </summary>
    private static JsonElement ParseArguments(PendingCall call)
    {
        if (call.Fragments is { } raw)
        {
            try
            {
                using var doc = JsonDocument.Parse(raw);
                return doc.RootElement.Clone();
            }
            catch (JsonException) { }
        }

        return JsonSerializer.SerializeToElement(call.Arguments);
    }

}
