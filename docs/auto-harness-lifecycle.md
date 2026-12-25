# 应用能力包与 SDK 基座改进

`Dougong.Evolution` 现在包含两条可执行路径。应用侧可以把提示词、上下文额度、工具白名单、完成检查与Skill作为一个版本评测和激活；基座侧可以生成源码补丁，在固定提交的隔离仓库中验证，输出待审材料。它们承接反馈入口，不将任何用户差评或模型自评直接视为晋级授权。

## 一次运行完整示例

```bash
dotnet run --project samples/auto-harness-lifecycle -c Release
# 可选：指定全新的结果目录，已有能力库不会被重置
dotnet run --project samples/auto-harness-lifecycle -c Release -- --output <新的结果目录>
```

这个示例实际运行Agent、工具、JSONL会话、反馈存储、开发/留出评测、整包激活与回滚，还在临时Git仓库中真正构建和执行一条回归用例。模型接缝是确定性的，SDK缺陷是显式种入的fixture，不是声称发现/修复Dougong的真实生产缺陷。fixture报告的token数是模拟模型用量，本地调用成本为0；计时来自实际运行。没有远程调用，也不代表生产质量或泛化证据。

应用路径：原包声称完成但没有执行verify，宿主完成检查拒绝；负反馈进入Intake，生成系统提示词方案；新包在开发和留出任务通过全部门槛后激活。旧会话仍使用旧包，新会话执行verify并通过宿主完成检查。回滚切换新建会话的默认包，已经绑定新版的会话不变。

SDK路径：真实Agent调用只读的固定源码探针，宿主从证据识别fixture的SDK问题；`ChatSdkPatchPlanner`通过确定性模型接缝生成统一diff。验证器从同一固定提交建立两个新仓库副本，检查原始回归退出1、补丁后退出0，留下`candidate.diff`、`review.md`和检查日志。原fixture库的未提交改动和HEAD保持不变。

## 应用能力包的导入与实际加载

```csharp
var store = new HarnessBundleStore(hostPrivateDirectory);
var definition = new HarnessBundle("assistant", [
    new(HarnessAssetKind.SystemPrompt, "main", "按任务合同工作，并保留检查证据。"),
    new(HarnessAssetKind.ContextPolicy, "context",
        JsonSerializer.Serialize(new HarnessContextPolicy(32000, 1024))),
    new(HarnessAssetKind.ToolPolicy, "tools",
        JsonSerializer.Serialize(new HarnessToolPolicy(["read_file", "verify"]))),
    new(HarnessAssetKind.CompletionCheck, "completion",
        JsonSerializer.Serialize(new HarnessCompletionPolicy(["task", "no-regression"]))),
]);
var version = await store.ImportAsync(definition, cancellationToken);
await store.ActivateAsync(version, 0, "宿主批准初始包", cancellationToken);
var pinned = await store.BindSessionAsync(sessionId, "assistant", cancellationToken);
var runtime = pinned.CreateRuntime(hostChatClient, availableHostTools,
    hostApprover, agentStore, hostSystemPrompt);
```

包必须恰有一个ContextPolicy、ToolPolicy、CompletionCheck；可有多个系统提示词片段和Skill。策略是类型化JSON，不是动态脚本。整个包最大1MiB，最多32个资产，每个资产内容最多65536字符；资产按种类/标识排序后序列化并按SHA-256存储，读回时校验字节哈希、长度、名称和策略约束。资产Target是逻辑标识，不会作为文件路径执行或写入。

`CreateRuntime`实际应用系统提示词、上下文窗口和输出额度，只向dispatcher注册白名单内且宿主已提供的工具；包内Skill使用经校验的内存内容加载。工具白名单是装配限制，实际权限继续由宿主审批器决定，不是OS安全边界。调用方拥有chat client的生命周期；绑定对象不会关闭共享客户端。

`AcceptCompletion(nativeOutcome, checks)`与Agent原生终态分离：原生Completed不是业务成功。所有提交的检查必须通过且有证据引用，必需检查不得缺少、同名不得重复，原生失败也不能通过。宿主执行真实检查，再把其结果交给该方法；SDK不会执行模型提供的任意“检查命令”。

所有资产共用一个active pointer，使用文件锁、expectedRevision和原子替换切换。`ListVersionsAsync`列出经校验的旧包，`RollbackAsync`交换当前/上一包，`BindSessionAsync`重开会话恢复原绑定。文件损坏时拒绝加载；已打开会话使用自己的经校验内存副本。存储是受信任本地目录，哈希不等于签名，也不承诺网络文件系统事务、断电后的目录元数据耐久性或垃圾回收。

## 统一评测与晋级

```csharp
var plan = new HarnessEvolutionPlan("assistant", "fresh-evaluation-set-v1", "my-domain-checks-v1",
    developmentTasks, validationTasks)
{
    Objective = HarnessOptimizationObjective.Quality,
    MaximumRounds = 3,
    Repeats = 2,
    MaximumTaskExecutions = 128,
    MaximumCampaignTokens = 100_000,
    MaximumCampaignCost = 1m,
    Currency = "USD",
    Gates = new HarnessPromotionPolicy
    {
        MinimumDevelopmentQualityGain = 0.01m,
        MaximumDurationRatio = 1.25m,
        MaximumTokenRatio = 1.25m,
        MaximumCostRatio = 1.10m,
    },
};
var optimizer = new ChatHarnessBundleOptimizer(chatClient, hostUsagePricing, "USD");
var result = await new HarnessEvolutionEngine(store, optimizer, hostEvaluator)
    .RunAsync(plan, cancellationToken);
```

宿主实现`IHarnessBundleEvaluator`，每次请求在独立上下文/工作区装配指定包，执行任务、必需完成检查与领域检查，返回质量分（0..1）、墙钟时间、token用量、同币种成本及证据引用。预期答案只在宿主验收器，主观评分须独立盲评。SDK能校验报告格式和门槛，不能证明宿主真的执行了检查、得分是否公正、价格是否准确。

`HarnessOptimizationRequest.Observations`提供当前开发基线中待优化的观察；`ProtectedObservations`包含当前基线中具有已通过检查的观察，部分失败题中的已通过检查也保留。`PreviousAttempts`按轮次提供所有先前候选的整包配置、是否保留、拒绝原因和实测开发结果；非法候选只提供规则拒绝记录，不伪造执行结果。下一轮可依据实际编译失败、行为退步或token/耗时超限调整方案，拒绝结果不再丢失。三类输入均不包含保留题或保留结果。评测器还可提供`HarnessTaskEvaluation.ExecutionEvidence`（可选JSON对象/数组，最多16384原始JSON字符）。引擎复制为独立快照并传给对应开发观察、成功保护与历史轮次；不会把保留题反馈交给生成器。可承载实际代码修改、工具声明和独立结果等分离的片段，模型自述不能因此成为验证通过。宿主负责源哈希/引用真实性、截断标记、去重和上下文预算。当前应用适配器只读取实际开发提交与原始代码，不读取参考修复或driver正文。

生成适配器可以返回带实际Usage的`HarnessOptimizationProposal.RejectionRule`（小写字母/数字/连字符的稳定规则ID），让非法结构化输出作为无任务执行的拒绝轮次进入历史；不会抛异常后丢失已发生的建议用量，也不增加轮数或绕过连续拒绝停止。提供方错误仍须记录底层实际用量，未知用量按原预算规则停止。

首次请求的历史为空；历史不跨独立campaign自动混合，当前基线仅在候选通过门槛后更新。

`ChatHarnessBundleOptimizer`会序列化完整请求，应用宿主也可实现`IHarnessBundleOptimizer`，让模型仅生成白名单内的类型化执行参数，再由宿主编译为包资产并实际装配。真实历史任务的适配器支持有预算的编辑前编译、首次提交编辑后的公开反馈、编译诊断上下文、实际输出上限与提交时机；所有检查沿用已有预算，参数不是可执行脚本。此类适配仍需要领域工具实现，SDK不会自动产生宿主领域工具。

`ChatHarnessBundleOptimizer`只获得当前包与开发观察，不获得保留题或结果。计费由宿主从响应UsageDetails定价，不接受模型JSON里的自报成本。总token优先用提供方TotalTokenCount，缺失时仅在输入/输出两者均已报告时相加，不将缺报当0。提供方的缓存token语义和价格由host adapter负责。生成调用也计入整个campaign预算。

质量目标允许对已通过但质量评分仍不足1的开发观察继续优化，要求开发平均质量至少提高预设幅度，同时逐题/逐次质量不得下降，原来通过的检查不得消失或退步，时间/token/成本总量不得超过原版的预设倍数。另一种目标`ResourceEfficiency`允许已通过的任务继续优化，在质量和检查不退步、其余门槛满足时，至少一项资源指标下降`MinimumResourceReduction`（默认5%）才保留。度量与阈值由宿主预先冻结，不作统计显著性承诺。

不能删减原包的必需完成检查；新包新增的必需检查也必须在评测中实际报告。自动优化默认不能扩大工具访问集合；需要增加工具时，宿主必须用`plan.AllowedToolIds`明确授权工具范围。代码补丁不是应用包资产，不能混入自动激活路径。

每个开发/验证集合2..16题，ID互斥；最多三轮、每题最多三次重复。重复/相同候选不重复执行，连续两个候选实测拒绝，或连续两次非法建议即停；协议错误和实测拒绝分别计数，仍共用最多三轮及所有费用/调用/任务/时间预算，允许在原有第三轮纠正一次格式故障。开发观察可复用，生成请求只有开发数据。最终候选才进入一次性保留验收；原版与候选顺序按重复轮次交替。保留验收要求质量和行为不退步，资源门槛仍适用；不强求再次达到开发集的最小增幅。稳定EvaluationSetId按包名持久占用，取消/失败仍保留，不能换名字绕过旧题复用。

未知/不完整基线不生成候选，缺少受预算约束的用量时停止；不完整候选不能保留。默认严格要求成本和token数据，不把“没记录成本”当免费。费用/token预算按已返回的用量在调用后核对，可能被最后一个在途请求越过；不能撤销提供方已计费的调用。中断/失败调用可能缺报，KnownCost/KnownTokens只代表已获得的数字，宿主仍应保存底层账本。次数与总超时是独立硬限制，回调须支持取消并负责终止自己的工作进程。

通过后按最初Revision原子激活整个包；并发人工切换导致ActivationConflict，不重试覆盖。CandidateOnly模式只返回已验收候选。已提交激活后如果最后日志写入失败，返回晋级事实并附日志故障，不谎报回滚。`ContinuousAutoHarness` 可按宿主提交的健康样本监控当前修订，并在阈值触发时回滚本监督器晋级的版本。没有宿主样本时不会自行观察生产流量。

### 从反馈方案进入执行闭环

入口保存的`evidence.json`和`proposal.json`可以反序列化后构建：

```csharp
var optimizer = new ApplicationProposalOptimizer(evidence, proposal, "USD");
var result = await new HarnessEvolutionEngine(store, optimizer, hostEvaluator)
    .RunAsync(frozenPlan, cancellationToken);
```

该适配器先校验完整源证据及引用，再把方案应用到当前包的同名资产；它只生成候选，不跳过基线、验收、资源门槛或激活检查。本地方案应用没有模型调用，用量为已知0。若改为模型生成，可使用ChatHarnessBundleOptimizer；其调用需报告实际用量。

## SDK 补丁生成、验证与审阅

```csharp
var validator = new SdkPatchValidator(privateValidationDirectory);
var context = await validator.CaptureSourceAsync(repositoryRoot, fullBaseCommit,
    allowedFiles, cancellationToken);
var planner = new ChatSdkPatchPlanner(chatClient, context);
// 交给Intake的sdkPlanner，或在宿主诊断为Sdk后调用。
var proposal = await planner.ProposeAsync(evidence, diagnosis, cancellationToken);
var result = await validator.ValidateAsync(new SdkPatchValidationPlan(
    repositoryRoot, fullBaseCommit, allowedFiles, [
        new("build", "dotnet", ["build", "Sdk.slnx", "--nologo"]),
        new("regression", "dotnet", ["run", "--project", "tests/Regression"],
            BaselineExpectedExitCode: 1),
    ]), proposal.Changes.Single().Content, cancellationToken);
```

源码从指定完整Git提交读取，不读取或覆盖当前未提交修改。生成器只收到宿主明确提供的文件、诊断和运行证据，最多8192输出tokens，返回纯文本统一diff；无法调用工具、测试、提交或激活。这里是代码候选生成能力，不等于诊断根因正确，生成用量可由宿主包裹chat client记录。

验证器对基线和候选各建立一个新本地clone，禁用checkout钩子；原仓库不应用补丁、不改分支/索引。命令由宿主预先提供为Executable+Arguments，不由模型生成，也不拼shell命令。检查数最多16，每项最长120秒，总时限最长30分钟；超时终止子进程树。KEY/TOKEN/SECRET/PASSWORD命名的环境变量不会转交检查进程，日志有体积上限。

只接受不超过256KiB的普通文本diff，逐项核对宿主文件白名单；拒绝路径越界、二进制、符号链接/子模块模式、歧义重命名及不适用的补丁。基线退出码必须符合预先声明，候选检查全部退出0；检查不能改动受测源码或索引。默认至少一条预先声明的失败回归必须转为通过，否则NoImprovement。没有观测回归修复而只做通用兼容检查的场景可由宿主显式关闭该要求，报告不会谎称已改善。

通过仅得到ReviewReady与`RequiresCodeReview=true`：输出`candidate.diff`、固定提交/补丁哈希、两组构建/回归日志、机器结果和`review.md`。这是一份已验证的待审材料，不代表批准，不自动向原仓库写入、commit、push、开PR或合并。代码评审和最终采用留给宿主现有研发流程。

clone和目录隔离不是OS沙箱；编译后的候选和宿主检查仍有本地进程权限。验证不可信代码时，宿主须把整个验证器放入合适容器/VM，不能把这条路径当作恶意代码隔离服务。没有承诺外部数据库/API副作用的自动隔离。

### 隔离 Agentic 编码与验证修复闭环（`AgenticPatchCampaign`）

需要多轮探索、复现与读错修复时，可使用 `AgenticPatchCampaign`（底层复用 `LoopAgentRuntime` 与 `ToolDispatcher`）：

```csharp
var validator = new SdkPatchValidator(privateValidationDirectory);
var campaign = new AgenticPatchCampaign(chatClient, validator, usageMeter);
var result = await campaign.RunAsync(plan, failures,
    new AgenticPatchOptions { MaxTokens = 120_000, MaxToolRounds = 24, MaxCheckRuns = 20 },
    delivery: optionalGitHubDraftDelivery, ct: cancellationToken);
```

- Agent 在固定提交的独立临时 clone 中运行，只能通过受控工具只读浏览/搜索受追踪文件（`list_files`、`search_code`、`read_file`）、仅修改 `AllowedFiles` 白名单文件（`edit_file`、`revert_file`、`show_diff`），并只能按名称运行宿主预先声明的检查命令（`run_check`）。
- 传入的失败证据与检查输出在送模前先经 `HarnessEvidenceRedaction.Redact` 脱敏；所有模型调用与检查执行均受 `MaxTokens`、`MaxToolRounds`、`MaxCheckRuns`、`Timeout` 约束，缺失或非法用量会显式失败而不补零。
- 默认要求所有声明检查都在**最新一次编辑对应的 diff 哈希**上全部通过后，`submit_patch` 才允许封存补丁；提交后仍交给 `SdkPatchValidator.ValidateAsync` 在两份全新独立 clone 上重做基线/候选双验证，原仓库始终保持未改动。
- 同样受本地目录/进程边界限制，不等价于 OS 沙箱；真实任务上的泛化提升仍须经独立保留集与宿主评审验证。

### Meta 自身行为配对与统一编排（`MetaHarnessCampaign` 与 `AutoHarnessOrchestrator`）

- **`MetaHarnessCampaign`**：把 `AgenticPatchCampaign`、双 clone `SdkPatchValidator`、可选的 `IMetaBehaviorEvaluator`（在 `baseline` / `candidate` 两份克隆上分别跑开发集与一次性留出集配对，执行质量增益、逐例/逐检查零退步和耗时/token/成本比门槛）以及 `LocalMetaDraftDelivery` / `GitHubMetaDraftDelivery` 串为完整 Meta 进化闭环；PR 标题与说明严格从实测校验与行为数据拼装。
- **`AutoHarnessOrchestrator`**：把 `AutoHarnessScheduler` 聚合出的跨会话高优先级 `HarnessIssueCluster`、经 `HarnessTaskFactory` 提取的脱敏复现任务，按路由（`Application` / `Sdk`）以簇级独占认领分发给 M2（Expert 插件闭环）或 M3（Meta 闭环）处理器；已处理或中断认领的簇不会静默重放，且不自动绕过宿主审批激活或远端推送。

## 当前范围

后续新增的可执行扩展／源码验证／行为评测／交付连接见[可执行 Harness 扩展](executable-harness.md)。其首个 worker 契约用于提交续行；本地 Package 和 PR 草稿材料交付与远程创建 PR 有明确区分。真实效果仍以独立冻结批次的原始结果为准。

此次补齐的是：非Skill资产的整包执行/版本闭环、统一质量/资源/回归门槛、SDK补丁的实际生成与隔离仓库验证。跨会话信号聚合、失败回合任务草稿、证据脱敏和宿主驱动调度现已进入 SDK。领域验收器、执行环境和生产健康样本仍由宿主提供。真实任务上的稳定有效改善仍待证明；本轮没有替换历史Skill实验的否定结果。


## 本轮验收

2026-12-10 增加了独立的真实应用批次：[真实任务结果](../spike/Dougong.Evolution.Experiment/RESULTS-real-harness.md)。真实反馈 Intake、实际整包运行时和四道真实历史任务已执行，原版通过3/4；一次模型候选在合法性校验时被拒绝，尚未执行候选评测或保留验收，也没有晋级。原版保持、保留题未用。该结果为 NoImprovement，不能将下面的构造验收计作真实改善或成功晋级证据。

随后独立冻结了 [batch-v2](../spike/Dougong.Evolution.Experiment/RESULTS-real-harness-v2.md)：在新题运行前通过一次真实调用生成并封存合规的 SystemPrompt 候选，完成八次真实任务配对。原版3/4、候选2/4，质量退步，SDK按门槛拒绝晋级；原版保持，保留题未用。候选合规及实际配对的阻塞已消除，真实正向验收/晋级仍无证据。该结果与上一批分别保存。

[batch-v3](../spike/Dougong.Evolution.Experiment/RESULTS-real-harness-v3.md)保持原提示词，新增宿主工具执行profile：代码哈希绑定的检查凭证、后段强制公开验证、验证额度后编辑锁及提交凭证约束。原版2通过2失败，候选2通过1失败1未完成；锁题公开进程超时后被拒绝无凭证提交，清单题有行为退步。SDK拒绝晋级，保留题未用。结构实现及真实触发有证据，成功改善和晋级仍无证据；通用消费者须提供该宿主profile适配器，不能认为SDK本身自动实现所有领域工具约束。

[batch-v4](../spike/Dougong.Evolution.Experiment/RESULTS-real-harness-v4.md)新增有真实超时证据的失败交接和独立合同审查，审查与修复共享12次模型调用。八次交接全部完成，真实开发原版2/4、候选3/4、无旧通过行为退步，但token比1.2952>1.25，故NoImprovement、保留题未用、原版保持。审查两次格式未完成、一次有效；不把审查意见当行为裁判。随后仅追加[batch-v5](../spike/Dougong.Evolution.Experiment/RESULTS-real-harness-v5.md)，收窄为行为合同、规范负向缺字段、去除重复工具上下文；24+73控制通过，但一次建议将成功题引用为失败依据，被拒绝，0次任务执行。新增修复尚无新的真实配对证据，未晋级，全部先前否定结果保留。

用户再次授权的[batch-v6](../spike/Dougong.Evolution.Experiment/RESULTS-real-harness-v6.md)拆分失败F-观察和成功保护S-观察，一次真实建议正确绑定3失败/5成功、导入封存合规候选；24+81控制通过。新基线三题通过，锁题长文本以max_tokens结束、原生Completed却没有明确提交，宿主记为未完成，SDK返回IncompleteEvaluation，候选任务0、保留题未用、原版保持。引用修复已有真实通过证据，当前阻塞为截断后的有界交接收尾，尚无新的完整配对或成功晋级证据。

[batch-v7](../spike/Dougong.Evolution.Experiment/RESULTS-real-harness-v7.md)实现两侧一致的有界只提交收尾，不重置原时间/请求预算；24+91控制通过。重放v6实际截断后，由真实模型新增1次调用、约2.215秒完成持久提交，总逻辑4次请求、原耗时加收尾296.697秒，代码不变。这是交接集成证明，不是旧修复变成功。随后八次正式对照均完成提交，原版3/4、候选2/4，token比1.4536>1.25且行为退步；NoImprovement、原版保持、保留题未用。正式轨迹未触发额外收尾，收尾边界证明与修复效果分开报告，完整真实正向晋级仍无证据。

Evolution测试106/106，原内核与架构测试198/198，完整解决方案Release构建零警告错误，本地pack/API兼容检查通过。四个集成示例与无项目引用、全新缓存的包消费验收通过，消费程序实际装配了原已打包Agent上的整包运行时。包未发布，版本和既有API基线未改。证据与源码哈希在acceptance.json (`../artifacts/evolution-sdk/acceptance.json`)。
