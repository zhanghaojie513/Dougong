# Changelog

本文件记录**公开 API** 与可观察行为的变化。

格式参考 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)，
版本号遵循 [语义化版本](https://semver.org/lang/zh-CN/)。

## 关于兼容性

本项目处于 `0.x`，**不做向后兼容承诺**，但**每条公开 API 变更都会被自动检出并记录**。
完整规则见 [docs/compat-policy.md](docs/compat-policy.md)，要点：

- 八个 SDK 库（Kernel / Agent / Hosting / Ai / Mcp / Acp / HostProtocol / Evolution）都启用了 `EnablePackageValidation`，
  公开 API 的增删改会在 `dotnet pack` 时报 `CP****` 错误
- 删改公开 API 前先标 `[Obsolete]` 并写清替代方案，至少跨一个次版本
- **行为变化**（默认值、语义、输出格式）ApiCompat 检不出，必须在这里单独记一行

**这里只写"对使用者有影响"的变化**，不写内部重构。

---

## [0.3.0-alpha.4] — 2026-12-30

- Dougong.Evolution 新增可选的仓库覆盖定位、反例验证、经验保留、选择性复用和求解器选择接口。
- 默认求解器选择要求多个来源支持，并检查移除单个来源后的稳定性。实验策略不会自动激活。

## [0.3.0-alpha.3] — 2026-12-25

### Added

- `Dougong.Cli` 新增 `dougong harness run-app`：在指定仓库上跑 Auto Harness 应用闭环，产出待审材料。

### Fixed

- 进程外插件 worker 增加 zip-bomb 上限、路径约束和检查超时；单文件宿主通过 `AppContext.BaseDirectory` 与 worker 目录定位 `Dougong.Evolution.dll`，并在 RPC 进行期间持续检查工作集上限。
- `IsolatedHarnessPlugin` 的代理工具按真实参数向 worker 查询权限、执行计划和文件依赖；查询失败时关闭为 `ToolPermission.Unknown`，不再沿用初始化时缓存的 `ToolAccess.None`。
- NuGet 包与输出目录补齐 `Dougong.Evolution.PluginWorker.deps.json`。
- `HarnessReflectionLedger` 遇到损坏 JSON 时隔离原文件并失败关闭，不再把历史当成空账本；跨进程写入使用文件锁。
- `dougong harness run-app` 不再在无审批时激活种子基线，两克隆校验加冒烟只登记不可激活的 `IncompleteEvaluation` 评审制品；`approve` 在未激活时返回非零退出码。
- `SdkPatchValidator` 的隔离检查进程不再继承 `DOTNET_STARTUP_HOOKS`、分析器注入和 `LD_PRELOAD`/`DYLD_INSERT_LIBRARIES`。
- `GitHubDraftDelivery` 调用 Git 时启用 `core.longpaths` 并关闭 `core.autocrlf`，避免 Windows 超长路径与 CRLF 检出破坏交付克隆。
- Meta 锦标赛在未提供行为评估器时不再把 ReviewReady 候选记为质量增益 `1.0`；排序只依据已测到的检查结果与补丁规模。
- 可执行补丁在非 ReviewReady 校验时先记录失败原因与检查结果，再拒绝该候选。

## [0.3.0-alpha.2] — 2026-12-25

### Added

- `Dougong.Evolution` 新增 **E1 语义根因诊断与反思帕累托进化**：
  - `GroundedLlmHarnessDiagnoser`（含 `GroundedDiagnoserOptions`）：确定性快路径优先，对完整但无显性报错的隐性质量失败执行受限语义归因，强校验每条 `evidenceSequences` 必须真实存在于已提交轨迹中，编造引用/超预算/超时自动安全降级至 `Investigate`。
  - `HarnessReflectionLedger`（含 `HarnessReflectionEntry`）：按作用域持久化脱敏失败假设与否定约束，并自动向后续轮次注入 `priorReflections`。
  - `HarnessParetoTournament`（含 `HarnessTournamentOptions`、`HarnessCandidateScore`、`HarnessTournamentResult<TCandidate>`）及 `AgenticPatchCampaign.RunTournamentAsync` / `MetaHarnessCampaign.RunTournamentAsync` / `ExecutableHarnessCampaign.RunAsync(..., HarnessReflectionLedger?)`：支持多候选进化搜索与帕累托择优，Meta 锦标赛仅对开发集胜出者单次消费一次性保留集。
- `Dougong.Evolution` 新增 **E2 进程外隔离插件 Worker**：
  - `IsolatedHarnessPlugin`（含 `HarnessPluginIsolationMode`、`IsolatedPluginOptions`、`HarnessPluginFaultException`、`HarnessPluginWorkerHost`）及 `HarnessPluginRuntime.CreateRuntimeWithIsolatedPlugin` / `EvaluateCompletionWithIsolatedPluginAsync`，通过随包传递的 `Dougong.Evolution.PluginWorker`（`buildTransitive/Dougong.Evolution.targets`）在独立子进程中执行 `agent-plugin.v1`（环境变量密钥剥离 + 沙箱 `HOME`/`TMPDIR` + 硬超时 + 内存看门狗 + 崩溃整树强杀）。
- `Dougong.Cli` 新增 **E4 完整 `dougong harness` 命令闭环**：`status`、`work-orders`、`diagnose [--llm]`、`run-meta [--candidates K] [--github-pr OWNER/REPO]`、`approve`、`reject`、`rollback`，同时完整保留旧 `export|reserve|watch|once|verify|backup|restore` 归档命令兼容。

### Fixed

- `AgenticPatchCampaign` 与 `SdkPatchValidator` 在 Windows 隔离克隆修复中保持 LF 检出并安全清理只读 Git 对象目录。

## [0.3.0-alpha.1] — 2026-12-25

### Added

- `Dougong.Evolution` 新增基于 `LoopAgentRuntime` 的隔离 Agentic 编码与验证修复闭环 `AgenticPatchCampaign`（含 `AgenticPatchOptions`、`AgenticToolStep`、`AgenticPatchResult`），在固定提交的临时 clone 中支持只读代码探索、白名单文件编辑与回退、宿主声明检查迭代验证、最新 diff 哈希门禁以及双 clone 独立复核。
- 新增通用可回收插件扩展契约 `agent-plugin.v1`（`HarnessExtensionContracts.AgentPlugin`、`IHarnessAgentPlugin`、`LoadedHarnessPlugin`、`HarnessPluginRuntime`），支持在可回收 `AssemblyLoadContext` 中加载并绑定工具、执行前 `IToolInterceptor`、动态 `UserContext` 与完成检查，禁止遮蔽宿主工具、偷渡未授权工具或覆盖宿主检查。
- 新增 `AgenticExecutablePatchPlanner` 与 `HarnessHostActivationGate`，将 Agentic 代码修复接入 `ExecutableHarnessCampaign`，并以显式宿主确认闸门保护 CAS 原子激活。
- 新增 `MetaHarnessCampaign`（含 `IMetaBehaviorEvaluator`、`MetaBehaviorPlan`、`LocalMetaDraftDelivery`、`GitHubMetaDraftDelivery`）与统一编排入口 `AutoHarnessOrchestrator`，打通跨会话聚类→复现任务提取→簇级去重认领→Expert/Meta 进化→一次性留出行为配对与实测草稿 PR 交付。

## [0.2.0-alpha.10] — 2026-12-24

### Added

- Auto Harness 增加证据脱敏、基于已提交工具与构建记录的诊断、跨会话问题聚合、从失败回合生成评测任务，以及可持久统计的多会话调度。这些入口只产出待审材料，不激活版本，也不证明根因或真实任务收益。
- 八个 SDK 库的 ApiCompat 基线统一到 `0.2.0-alpha.10`。

### Fixed

- SDK 补丁验证、可执行扩展进程和生命周期样例向 Git 子进程保留 `GIT_CONFIG_*`。原先会去掉名称含 `KEY` 的 `GIT_CONFIG_KEY_n`，却留下 `GIT_CONFIG_COUNT`，导致固定提交读取失败。
- `ChatSdkPatchPlanner`、`ChatHarnessBundleOptimizer` 和 `ChatExecutableHarnessPatchPlanner` 在送模前过滤常见密钥和个人标识。本地证据原文保持不变。脱敏不能证明载荷可外发。
- 空响应诊断记录 thinking delta 数量。第 19 批中断请求没有重发，离线结果不计入原成绩。

## [0.2.0-alpha.9] — 2026-12-23

### Added

- Dougong.Evolution 增加无宿主参考实现时的共识验证与独立行为评分、本地及双模块修复经验复用、隔离仓库补丁，以及按故障描述定位 Python 和 JavaScript 生产声明。
- Auto Harness 增加多份验证结果的一致性检查。仓库修复预览仍须隔离验证，词法相似不能证明根因一致。

### Fixed

- Dougong.Ai 支持省略冒号后空格的 SSE 数据和跨行事件。空响应异常记录负载数量，并区分输出达到上限和缺失终止信号。

## [0.2.0-alpha.8] — 2026-12-18

### Added

- Dougong.Evolution 新增日常任务反馈、隔离编辑和 JavaScript 项目评测，支持工具依赖验证、多跳路径诊断和提交失败恢复。
- 新增 HarnessOpenVerifier 和 HarnessProjectCatalog.RepairAsync，使用宿主参考实现校验模型生成的测试输入，独立复核修复建议。此功能依赖 Jint 4.18.2。
- 开放编程任务的质量晋级要求独立行为检查也有增益。测试生成的用量和时间计入预算。

### Fixed

- Dougong.Ai 改进 Anthropic Messages、OpenAI Chat Completions 和 Responses 流式用量统计，减少总 token 数缺失。

## [0.2.0-alpha.7] — 2026-12-16

### Added

- Dougong.Evolution 新增 HarnessService，支持从目标生成可校准的评分规则、冻结开发集与一次性保留集、配对评测、打包、晋级与回滚。
- HarnessGrouping 支持无工具的分组工作流。AutonomousHarnessPlanner 可按开发证据修改已启用 Skill 的正文，保留元数据。
- 包含主分支合入的跨业务验证、持续监控、SDK 补丁双克隆验证和 GitHub 草稿交付接口。
- Dougong.Ai 新增 OutboundHttp.CreateWithHandler，协议处理器共用代理与超时配置。
- Dougong.Cli 提供 NuGet 清单导出、持续评测与本机备份恢复命令。

## [0.2.0-alpha.6] — 2026-12-14

### Added

- 新增可选包 `Dougong.Evolution`：反馈驱动的 Auto Harness，支持执行轨迹诊断、模型生成改进策略、工具顺序/重复调用/上下文/结果交付扩展、配对评测、隔离保留集验证、原子能力包晋级与回滚。
- `HarnessTraceDiagnosis`、`AutonomousHarnessPlanner` 与 `AutoHarness.OptimizeAsync` 接入真实 Agent 宿主；CLI/ACP 会话可采集真实长任务，采集不重发模型请求。
- 可执行 Harness 扩展、源码补丁规划与本地成果交付路径进入 SDK；候选在宿主门槛内隔离编译、评测，成功后才产出可消费包。

### Changed

- 流式连接器保留终结事件中的 `FinishReason`、模型标识和完整用量；Anthropic 分段用量不再用缺失字段覆盖已有快照。
- 工具参数不是 JSON 对象、包含重复键或映射失败时，会作为畸形调用交给派发器拒绝，不再静默当作空参数执行。

## [0.2.0-alpha.5] — 2026-12-07

### Added

- `TaskContextAssembler` 及任务上下文模型：按当前任务召回当前工作区生效决策，保留精确修订与来源；支持显式交接、排除、确定性排序和最终包装/JSON字符预算。交接完整保留或整项省略，决策允许有界前缀裁剪。
- `LoopAgentRuntime.UserContext` 可选 init 钩子：每个运行构建一次临时 user 上下文，原输入保持不变；不写入会话历史或压缩摘要，计入用量与压缩预留。失败和取消不复用旧资料。

## [0.2.0-alpha.4] — 2026-12-04

### Added

- `TaskHandoffStore`、交接内容/修订模型、`TaskHandoffDraftBuilder` 与 `TaskHandoffContinuation`：从真实会话生成可审阅草稿，显式确认不可变修订，复核 Git、文件及关联决策后生成新会话接续输入。历史检查保留精确来源及通过/失败/未执行/待核实状态，接续不隐式继承权限或重跑命令。详见 [任务交接](docs/task-handoff.md)。

### Changed

- 项目决策记忆与任务交接共用内部修订日志实现；决策记忆公共 API 和原 JSONL 格式保持兼容。

## [0.2.0-alpha.3]

### Added

- `Dougong.Agent` 新增项目决策记忆模型、来源引用和原文摘录、追加式修订存储及有界检索。
- 候选修订在批准前保留上一条有效决策，批准和停用均要求最新修订号。历史修订可精确读取。
- 新增 `project_memory_search`、`project_memory_read` 与 `project_memory_propose` 工具。模型提议保存为候选，由宿主审核启用。
- 检索按工作区隔离，并限制条目数和总字符数。核验时间由调用方提供，存储不会自动推断来源已经核实。

## [0.2.0-alpha.1] — 2026-11-13

**目标框架从 `net10.0` 升到 `net11.0`。**

### Changed

- **全部包与 CLI 改为 `net11.0`**（.NET 11 于 2026-11-10 正式发布）。
- `global.json` 固定到 SDK `11.0.100`。

### 升级须知（对使用者是破坏性变更）

- **需要 .NET 11 运行时**。`Dougong.Cli` 是 `dotnet tool`，装完之后运行需要
  net11 运行时；SDK 包的使用方也必须把项目目标改到 `net11.0`，否则拿不到
  `lib/net11.0/` 下的程序集。
- **.NET 10 是 LTS（支持到 2028-11），.NET 11 是 STS（到 2028-05）**。
  这是一次用"更长的支持期"换"更新的运行时"的取舍，已与桌面端一起决策。
- API 本身**没有破坏性变更**：ApiCompat 只报 `PKV006`（基线包还是 net10 目标框架），
  没有任何 `CP****`。基线已按新 TFM 重建。

### Note

- 顺带把散落在 31 个文件里的 53 处 `net10.0` 硬编码一并改掉——它们分布在
  tests 与 scripts 里，**改漏不会让编译失败**，只会在运行时找不到 DLL
  或发版验证时报错。

## [0.1.25-alpha.1] — 2026-11-12

**修正能力清单里的一个假缺口：子进程执行不需要进程组隔离。**

### Note

- **删掉"无进程组"这条备注，并把它从 🟡 改成 ✅。**

  上一轮我按这条备注去实现了"用 perl `setpgrp` 让命令进独立进程组 +
  按组杀"，代码写完、在 macOS 上验证通过。然后做了一次决定性实验：

  > 父 sh 存活，子进程用 perl `setpgrp` 另建进程组 → `Kill(entireProcessTree)`
  > → **残留 0**

  **`.NET` 的 `Kill(entireProcessTree)` 按父子关系遍历，能跨进程组**。
  它本来就能做到，按组杀是重复劳动。实现已全部撤销。

  **当初为什么误判**：我拿 `(sleep 50 &) ; exit 0` 测出残留，
  但那个场景里**命令自己先退出了**——而真实执行器只在
  `WaitForExitAsync` 抛异常时调 `KillTree`，那时父进程必然还活着。
  把"理论上存在的漏洞"当成了"实际存在的漏洞"。

  唯一杀不到的是命令自己 `setsid`/`nohup` 主动脱离的进程——
  那是用户明确要求脱离，按设计不杀。

- 领域 6（沙箱与进程）完成度 17% → 36%，总计 67% → **69%**。

## [0.1.24-alpha.1] — 2026-11-12

**修一个"能力完整、用户开不了"的假功能：推理强度档位无法从配置触发。**

### Fixed

- **`reasoning_effort` 现在可以写进 provider 配置了。**

  翻译层（`ThinkingParameters`）早就写好了，三个协议各实现了
  "中性档位 → 各家字段"的映射，`wire` 套也验了每种写法输出正确。
  但它读的是 `ChatOptions.AdditionalProperties[dougong.reasoning-effort]`
  ——而**没有任何一处往那里写**：TOML 里没有这个键，白名单也不允许。

  于是用户改配置什么都不会发生，且不会有任何报错。这与
  "界面能切预设、引擎行为不变"是同一类假功能。

### Added

- `ChatProviderConfig.ReasoningEffort` 与 `LoopAgentRuntime.ReasoningEffort`
  （后者用 `init` 属性，不改构造签名，ApiCompat 无破坏）。
- 配置键 `reasoning_effort`，取值是**中性档位**
  （`minimal` / `low` / `medium` / `high`），由协议层翻译成
  `reasoning_effort` / `thinking.budget_tokens` / `output_config.effort` 等。
  让用户填 provider 字段名，等于把"哪家怎么叫"泄漏到配置里，换 provider 就得改配置。
- 检查 `reasoning-effort-is-reachable-from-config`：逐环断言
  白名单 → 解析 → 配置字段 → 装配 → 运行时写入，任何一环断了都报。
  反证：断开运行时注入、删掉白名单任一处，检查分别变红。

## [0.1.23-alpha.1] — 2026-11-10

**修一个让版本守卫失效的竞态：读取的内容与版本来自两次独立读盘。**

### Fixed

- **`read_file` 返回的内容与版本可能不对应**，导致版本守卫被绕过、
  静默覆盖别人的改动。

  原先是 `ReadTextAsync` + 单独的 `StatAsync`——两次独立读盘。
  实测（2026-11-10）：读到"版本A"的内容，期间文件被改成"版本B"，
  `StatAsync` 返回的是 B 的版本。模型拿 A 的内容配 B 的版本去写，
  守卫判定通过，**把别人的改动覆盖掉了**。

  版本守卫存在的全部意义就是防这件事，而两段读之间的窗口把它废掉了。

  `EditFileTool` 有同一形态（顺序相反，窗口一样存在）：它虽然不会静默覆盖
  （`MustMatchVersion` 会 fail-closed），但会误报冲突，让模型做无效重试。

### Added

- **`IFileSystem.ReadTextWithVersionAsync`**：一次读盘同时返回内容与版本。
  **带默认实现**（读内容 + 再 Stat + 比较），因此加它不破坏第三方实现——
  实测 `dotnet pack` 的 ApiCompat 通过，旧实现无需修改。
  但默认实现仍不保证原子性，自有实现应当覆盖；本地实现只读一次并用同一份
  内容算版本。

- 两条检查：`read-returns-content-and-version-atomically`（结构性地断言
  实现里没有第二次读盘）、`read-file-tool-does-not-split-read-from-stat`
  （断言工具用的是原子方法）。

### Note

**为什么不用竞态去验**：时序窗口极短，测试里插不进改动——把实现改回两步读，
那种"行为检查"仍然绿。所以判据改成结构性的：看代码里有没有第二次读。
这条教训值得记：**能稳定复现的才叫检查，跑一次绿了的不算**。

## [0.1.22-alpha.1] — 2026-11-10

**线上格式审计：新增两条检查，覆盖全部 33 个可序列化类型的属性命名与载荷完整性。**

### Added

- **`wire-property-names-are-camel-case`**：把契约里每个具体类型都构造样本、
  真的序列化一遍，逐个属性断言线上是 camelCase。

  桌面端报过"同一条消息里 `sessionId` 与 `Key` 并存"，本版复核**复现不出来**
  （实测全部 camelCase）。但"复现不出来"不等于"不会发生"——真正要防的是
  有人给某个属性加 `[JsonPropertyName]` 却没统一风格：那种改动编译期
  完全看不出来，只有抓包或这条检查能发现。

  反向验证：给 `SwitchPermissionPresetCommand.Key` 加
  `[JsonPropertyName("Key")]`，两条检查同时报红——**正好复现桌面端看到的那个现象**。

- **`non-null-payload-fields-reach-the-wire`**：非空、非抽象类型的属性
  必须真的出现在线上。防的是"属性存在、类型正确、编译通过，但序列化时
  因为 `JsonIgnore` 或命名不匹配而没上线"，而对端把它当缺失，
  契约里又是 `required`，于是直接反序列化失败。

  反向验证：给 `WatchPermissionPresetsCommand.Enabled` 加 `[JsonIgnore]`，
  检查报出"该字段没上线，对端会当成缺失"。

### Note

两条检查都做过"真的在验东西"的确认——临时插桩数过一次，实际序列化了
**33 个类型**，不是空转（构造不出样本时静默跳过是最容易出现的假通过）。

## [0.1.21-alpha.1] — 2026-11-10

**修正两处"文档声称的行为与实际不符"（桌面端实测反馈）。**

### Added

- **`HostProtocolContract.TryParse<T>`**：解析一条消息，**未知判别器折成
  `false`、不抛异常**，并用回调报出原始判别器值。

  这是补一个**从未兑现的承诺**：契约里原写着"不认识的判别器要忽略，不是崩"，
  但实测直接 `Deserialize` 会抛 `JsonException`
  （`Read unrecognized type discriminator id '...'`）。
  框架层无法自动降级——多态根是抽象的，`FallBackToBaseType` 与
  `FallBackToNearestAncestor` 都要求能实例化目标类型，两个选项在这里都不生效
  （实测两者仍抛）。所以把 try/catch 收进契约包，宿主用 `TryParse` 即可。

  **只吞判别器相关的失败**：缺必需字段、JSON 损坏仍照抛——真错误被当成
  未知消息静默跳过，比崩更难查。

### Fixed

- **两处文档声称与实际不符**，都会误导下游：
  1. `Protocol.cs` 的"忽略未知判别器"（见上）。这条是"加新类型不用升 Version"
     的唯一依据，不成立则那个判断没有支撑。现已改成如实说明，
     并给出 `TryParse` 作为兑现方式。
  2. `ProtocolMapping.Map` 的"编译期就暴露"——实际是**运行时**。
     `_ => throw` 分支会接住任何新增值，编译器认为已穷尽，不报 `CS8509`
     （实测：加枚举值后构建零警告）。危害具体：那句话会让人升级 SDK 时
     放心跳过 CHANGELOG。桌面端就照抄了它写进自己的注释。

- **`unknown-method-is-explicitly-handled` 检查原先断言的是相反的行为**
  ——它要求"必须抛异常"，与文档的"要忽略"矛盾，而检查是绿的，
  于是假承诺一直留着。现在两边都钉：裸 `Deserialize` 确实抛，
  `TryParse` 确实不抛且不吞真错误。

- 新增 `new-enum-value-fails-at-runtime-not-compile`：用伪造的枚举值走映射，
  钉住"新增值必须抛，不能被静默默认值接住"。

## [0.1.20-alpha.1] — 2026-11-10

**回应桌面端 2026-11-10 的三个问题：真功能验证 + 定位澄清。**

### Added

- **两条"真功能 vs 假控件"检查**（`host-protocol-server` 套）：
  - `permission-switch-affects-real-approval`：建真实审批链
    （`PermissionPolicyApprover(PresetApprover(inner, presets))`）、
    真派发一次带副作用的工具调用，数内层审批器被问几次。
    **只查 `presets.Current` 不够**——那只能证明"对象改了"，
    证不了"引擎读的是它"。
  - `subagent-list-sees-real-registry`：比对工具实际持有的注册表
    与协议层返回的列表，证明同源。两份注册表会让
    `subagent/list` 永远为空而引擎在跑——"界面零个、额度在烧"。

- **两条"判别器真的上线了"检查**（`host-protocol` 套）：
  `every-command-serializes-its-method` / `every-event-serializes-its-method`。
  原有的 `all-derived-types-register-discriminator` 只查特性登记，
  而"登记了"不等于"序列化出来了"——同名属性撞掉判别字段、
  自定义 converter 绕过多态、基类被改成非抽象，这三种都会**静默**
  丢 `method`（不抛异常，对端当未知消息丢弃，界面"点了没反应"而日志空白）。
  所以判据改成看**输出文本**，不看反射。

### Changed

- **`HostProtocolServer` 的定位写清楚了**：最小参考实现，
  **不是给宿主复用的框架**。类 sealed、分发点是私有 switch，
  即使去掉 sealed 也没用——分发逻辑不认识宿主的命令。
  宿主有自己的协议命令时，正确做法是保留自己的服务端循环，
  只复用契约类型与 `ProtocolMapping`。（桌面端实测：744 行 IpcServer
  承载 `fs/*`、`models/*` 等命令，用不上本类。）
- **`IHostSessionProvider` 的两个方法补了装配约束**：
  `Permissions` 必须返回引擎审批真正在读的那一份，
  `Subagents` 必须是构造三个工具时传进去的同一个实例。
  接错会让 C5/C8 变成空转的开关。

## [0.1.19-alpha.1] — 2026-11-09

**两件事：底部改为三行固定块；宿主契约补上权限预设与子 agent（C5 / C8）。**

### Added

- **`Dougong.HostProtocol` 补上权限预设的契约**（桌面端 C5）：
  `ListPermissionPresetsCommand` / `SwitchPermissionPresetCommand` /
  `PermissionPresetListedEvent`，以及 `PermissionPresetInfo` /
  `PermissionPresetState`。此前 `PermissionPresets` 只在引擎里，
  桌面端拿不到——它若自己引用 `Dougong.Agent` 再实现一遍，
  就绕过了 HostProtocol 这个唯一契约，变成两套并行语义。

- **`Dougong.HostProtocol` 补上子 agent 的契约**（桌面端 C8）：
  `ListSubagentsCommand` / `TakeSubagentResultCommand` /
  `CancelSubagentCommand` / `SubagentsListedEvent` / `SubagentUpdatedEvent`，
  以及 `SubagentInfo` / `SubagentOutcome` / `SubagentRunState`。
  子 agent 消耗同一份额度却不在主对话的条目流里，界面此前完全看不见。

- **`Dougong.Hosting` 新增 `ProtocolMapping`**：引擎类型 ↔ 协议形状的映射。
  **所有宿主共用这一份**——"引擎枚举对应协议枚举"这条知识若留在各宿主里，
  每个都要重写一遍，而写错是静默的（枚举加值时两边都编译通过，
  只是那个值在界面上显示成别的东西）。为此 `Dougong.Hosting` 新增对
  `Dougong.HostProtocol` 的引用（L2 → L0，分层允许）。

- **`SubagentHandle` 补 `StartedAt` / `ParentTurnId` / `ToolRounds` /
  `CurrentStatus` / `IsRunning` / `Complete()`**。前三个是宿主回答
  "这个子 agent 跑了多久、是哪一轮派的、跑了几轮工具"所必需的；
  `CurrentStatus` 把"已结束但结果未取走"这条判断收成一份，
  不让每个宿主自己拼 `IsCompleted` 与 `Result`。

### Added（协议服务端）

- **`Dougong.Hosting` 新增 `HostProtocolServer`**：宿主协议的参考服务端。
  从裸 `Stream` 读 `ClientCommand`、向裸 `Stream` 写 `ServerEvent`（按行分帧的 JSON）。
  能力由 **`IHostSessionProvider`** 注入，服务端只认接口——
  **不引用任何具体宿主工程**，桌面端 / CLI / 第三方各给各的。

  - 已实现：`permission/presets`、`permission/switch`、
    `subagent/list`、`subagent/result`、`subagent/cancel`
  - 其余命令（`turn/start` 等）明确回 `CommandFailureReason.Unsupported`，
    **不假装支持**。静默不响应是最坏的形态：客户端只能等到超时，
    用户永远看不到原因。

- **子 agent 完成时会主动推送 `subagent/updated`**（事件驱动，不必轮询）。
  引擎侧新增两个通知源：`SubagentHandle.Changed`（单个句柄结束）与
  `SubagentRegistry.Completed`（任一子 agent 结束，注册时自动转发、
  注销时自动摘下）。服务端在第一次见到某会话的注册表时订阅它，
  之后每次结束都推一条。

  此前 `subagent/updated` 只在契约里存在，**服务端从未发出过一条**——
  因为引擎根本没有可订阅的通知源。契约先于实现存在时看不见这个洞。

- **子 agent 启动时也推送**（`Started` 事件）。此前只推完成——
  界面要等它跑完才知道它存在过，而那时它已经开始花额度了；
  多子 agent 并发时"谁先开始"在轮询模型下完全看不到。
  现在一条 `Started`（Running）+ 一条 `Completed` 构成完整生命周期。

- **新增 `permission/watch` 命令：权限变更的可选广播**（默认关闭）。
  单窗口客户端自己切、自己收响应就够了，多推是多余的一帧；
  只有"多个界面同时看同一个会话"（例如 Dock 浮动窗与主窗口并存）
  才需要。订阅是幂等的，`Enabled: false` 可退订。
  广播那条**不带 `RequestId`**（它是状态更新，不是对某条命令的回答）。

- **`ServerEvent` 补 `RequestId`**。此前只有 `ClientCommand` 有它，
  而事件从不回传——命令与响应只能靠"顺序"配对，一旦有推送事件插在中间就失效。
  契约先于实现存在时看不到这个洞；补服务端时第一件就撞上。

- **新增 `CommandFailedEvent` 与 `CommandFailureReason`**
  （`Unsupported` / `Invalid` / `Conflict` / `Failed`）。
  失败也是事件，带 `RequestId` 与原来的命令配对。
  四种原因分开是因为客户端对它们的正确反应不同：
  `Unsupported` 该隐藏入口（重试永远不会成功），`Failed` 该显示错误并允许重试。

### Fixed

- **回合运行期间终端完全无响应**：`runtime.RunAsync` 不带取消令牌，
  且没人订阅 `Console.CancelKeyPress`。重试退避时按 Ctrl+C 无效——实测进程
  继续重试 30 多次，唯一出路是杀进程。现在每轮一个新令牌，
  Ctrl+C 第一阶段取消当前回合（回到提示符，可继续对话），
  再按一次才退出进程。

- **锚定模式下 `LiveRegion.Clear()` 不清屏**，退出后底部三行留在终端上
  （用户回 shell 还能看到「重试中…」）。根因是 `Clear()` 只调相对模式的擦除，
  而那个方法在锚定模式下直接返回。现在锚定模式逐行清三行，且在
  **复原滚动区之前**完成。真机验证：`/exit` 之后字节流是
  `清 38/39/40 行 → ESC[r`。

- **`CommandFailedEvent.Method` 与多态判别器 `<c>method</c>` 撞名**，
  序列化时抛 `InvalidOperationException`（"conflicts with an existing
  metadata property name"）。这个冲突在编译期看不出来，只在第一次序列化时炸。
  已改序列化为 `failedMethod`。

- **忙时活动行跑到了输入行下面**（用户 2026-11-05 报告，附实机截图）。
  根因不是排版算错，而是**底部块待在正文滚动区里**：正文一长，整块被推走，
  想让块留在原地就只能按绝对行号重画，而正文又从那些行写起，
  于是"谁后画谁赢"，次序完全由时序决定。现在用 DECSTBM 把正文限制在
  `1..height-3` 内滚动，底部三行**物理上不可能被正文碰到**——版式变成
  结构保证，而不是时序巧合。

- **`SubagentHandle.Completion` 的初值是 `Task.CompletedTask`**，
  于是刚创建、还没交给运行器的句柄立刻被判成"已结束"。此前没人用它
  判断"是否在运行"，所以这个洞一直没暴露；补宿主可见性时第一个就撞上。
  改为永不完成的 `TaskCompletionSource().Task`。

### Changed

- **活动行与状态栏拆成两个独立槽位**（撤销 0.1.18-alpha.1 的"单行合并"）：
  - 活动行：spinner + 面孔 + 阶段文案 + 阶段耗时，**仅忙时**出现，
    位于输入行**上方**
  - 输入行：`> ` 常驻
  - 状态栏：模型 · 上下文占用，**常驻**，贴屏幕最底
- **状态栏不再显示本轮耗时**：那是"这一轮跑了多久"，属于事件，归活动行。
  两处都显示同一件事只会让人怀疑它们不一致。
- **用户输入会写进正文转录**：输入行在底部块里，终端回声留在那一行、
  下一轮就被覆盖。现在提交时由底部区域把 `> 输入` 重新写进正文区。
- **窄终端与高度未知的终端退回单行**（忙时活动行、闲时状态栏）：
  三行版式依赖滚动区与绝对行定位，那两档都不具备。这是有意的降级，
  不是缺失。
- 启动面板的高度判据把底部预留从 2 行改成 3 行。
- **`SubagentStatus` 追加 `Running` 到末尾**。插在开头会让已有三个值
  全部后移一位，那种错位在日志里就是一个词对不上、查起来毫无线索
  （ApiCompat `CP0011` 拦下过一次）。

## [0.1.18-alpha.1] — 2026-11-05

**终端呈现改造：全屏化、`DOUGONG-HARNESS` 字标、启动面板、单行状态行、黑白灰默认。**

按 `tui-fullscreen-hermes-parity-plan.md` 实施。前五片（P1–P5）是版式基础，
后四片（P7–P10）对齐 Hermes 的启动页——**面板里装的是本次运行的真实清单**
（已注册工具、MCP 连接状态、已发现技能），不是宣传文案。

### Added

- **启动清屏 + 光标归位**（P1）：只在 Rich/Narrow 且未重定向时执行。
  **不用备用缓冲区**——那会让历史不进 scrollback、SSH 下更脆。
- **终端高度探测**（P1）：`TerminalCapability.Height`。读不到记 0，
  **不降档**——宽度已证明是真终端，降成 Plain 会把颜色和边框一起丢掉。
- **云拱字符画首页**（P2）：四档（full 30×18 并排 / stacked / compact 20×12 /
  ascii 24×14 / text）。字符画由 `scripts/gen-yungong-art.py` 从品牌素材生成，
  不手抄。**每档各有自己的高度下限**（full 28 / stacked 34 / compact 31 /
  ascii 21 行，均含底部状态行与提示符），放不下就降档或退回单行——
  否则底部区域会被挤出屏幕。
- **单行状态行常驻**（P4）：忙闲共用同一个槽位（照 Hermes），
  空闲时不消失。段分隔符 `·` 改 `│`。渐进披露：放不下的整段丢弃而不是截断。
  窄终端把上下文压成 `12K tok`。未调用过模型时显示 `≤1.0M`（窗口容量）。
- **`DOUGONG_THEME=mono|zhugou`**（P5）：默认黑白灰。
- **启动字标 `DOUGONG-HARNESS`**：5 行半角块大字，逐行暖色渐变。
  两档排法（宽 ≥ 89 单行 / ≥ 41 折成两段），再窄则整个不画、退回云拱形象。
  **字标是可丢的装饰**：它按"正文放完之后的剩余高度"自决画不画，
  单行排法要 6 行、折行排法要 12 行；不够就不画，绝不挤掉正文或底部区域。
  字形表在 `Terminal/BigText.cs`，11 个字形（`DOUGONG-HARNESS` 的字母与连字符）。
  **这是"默认黑白灰"的唯一例外**：正文与强调仍是灰阶，暖色只出现在启动页顶部。

  > 为什么给字标开这个例外：5 行实心块字在灰阶下会糊成一片，看不出是个字标。
  > 面积受限（滚走就没），不影响"终端默认黑白灰"这条约束的整体成立。

- **启动面板（边框盒）**：字标下方是细边框盒，左栏云拱形象 + 模型/供应商/
  路径/会话号，右栏是**本次运行的真实清单**——已注册工具、MCP server 连接状态、
  已发现技能（按来源分组，超出显示 `+N more`），末行是
  `19 tools · 27 skills · <版本>` 汇总。
  框线是半角（`─│┌┐└┘`），宽度 < 50 列时不画框、退回原版式。

  > **面板里的数字全部来自运行时装配结果**：工具取 dispatcher 的冻结描述符、
  > MCP 取实际连接结局、技能取 `SkillCatalog`。装配失败时不出面板——
  > 假报一个数字比不显示更糟，用户会照着不存在的配置去排查。

- **富终端启动后打印欢迎语与 Tip**：`输入消息开始，或 /help 查看命令。`
  + 一行 Tip（`/where` 与 `/status` 各干什么）。Plain 档不打——逐字断言。

### Changed

- **首页打印时机后移到运行时装配之后**（富终端）。原先是清屏后立刻打 banner，
  于是启动页只能写"我们支持什么"，写不了"这次实际有什么"——那是它与
  Hermes 版式最大的差距。代价是启动时会先出现 `kernel=` / `durability=`
  几行，然后才是面板；这几行本就是运行时事实，从面板下方挪到上方不算信息损失。
  **Plain 档不动**：它的顺序被 46 个套件钉住，仍在清屏后立刻输出。

- **默认强调色从金黄 `#C9A227` 改为近白 `#E8E8E8`**（P5）。
  这是**视觉破坏性变更**——老用户会发现颜色变了。依据是
  `yungong-refined/设计理念.md` 的"终端默认保持黑白灰，不因神话参照
  引入黄金配色"（2026-10-30，晚于早先"用金色"的写法）。
  **语义色 `Ok`/`Warn`/`Error` 不变**——"红=错误"是信息编码，不是装饰。
- **提示符由底部区域画，不再是正文**（P3）：为的是让底部两行**都**由区域
  接管，不再与正文抢光标。版式是 **提示符占 `height-1`、状态栏贴最底
  `height`**——与 Hermes 实机截图一致（活动行 → 输入框 → 分隔线 → 状态栏）。
  方案文档 `tui-fullscreen-hermes-parity-plan.md` §2.3 写的"状态行在输入行
  上方"是错的；照它做出来的版本由用户当场指出，已改正。
- **工具汇总行不再重复报耗时**（P4）：状态行已常驻显示本轮时长。
  没有底部区域时（Plain 档）照旧报。
- **`/status` 显示终端档位与主题**（P5）。

### Fixed

- **超过 80 列的自绘内容被 Spectre 自行折行**：`Output.CreateConsole` 没设
  `Profile.Width`，Spectre 在非交互模式下按 80 列兜底，于是 89 列的字标
  被切成 78 + 11 两段——看起来像"字形画错了"，实际是排版被代劳。
  现在按 `Capability.Width` 设定。**这一处不修，任何超过 80 列的自绘内容
  都会被重排**，而症状很容易被误判成字符画本身的问题。

- **启动到首次提问之间底部是空的**（P4 回归，真机发现）：状态行只有
  泵线程与轮次结束两个触发点，而那段没有轮次。加 `ShowIdle()` 在挂载后
  立刻画一次。检查分两层——单靠行为检查会漏（它自己调方法，验不出
  `Program.cs` 有没有调）。

- **`--list` 把"正在使用的会话"报成"序号缺口（不可续跑）"**：写者持有
  `FileShare.None` 的写租约，扫描打不开文件，走了 `catch (IOException)`——
  而那条分支原先与"序号真被破坏"返回同一个值。两者的处置完全相反：
  前者等一下再看，后者要恢复数据。现在 `SessionSummary.IsUnreadable` 区分它们，
  列表显示"正在使用（另一个进程持有写租约）"。
- **VT 模拟器不做真滚动**（测试盲区）：`
` 原先只把光标钳在最后一行，
  而真实终端会整屏上移——"正文写满把区域顶掉"这类缺陷因此在模拟器里
  完全看不出来。现在真滚动，并补上 `ESC[row;colH`（P3 的锚定用它）。

## [0.1.17-alpha.1] — 2026-11-03

**P2：后台作业、计划模式、文件引用、消息级反馈、会话内换目录、技能、拦截钩子、
重复调用提醒、权限预设、出站代理、会话投影、子 agent、会话目标。**

P2 到此收官：14 项完成，1 项明确不做（真 PTY，归属桌面端），
1 项暂缓（远端执行 SSH，没有场景）。

### Added

- **`JobRegistry`**：进程内后台作业注册表。启动子进程后立即返回，
  之后按游标多次读取输出。照 dsh 的 `dsh-jobs-local`：
  环形缓冲按字节保留（默认 256 KiB）、游标只进不退、按 owner 限并发（默认 10）。
- **四个作业工具**：`job_start` / `job_output` / `job_stop` / `job_list`。
  分动作而不是一个带 `mode` 参数的工具——模型靠名字选择，
  `job(mode=read)` 会让它频繁选错。
- **`JobSnapshot`**：作业状态快照，带 `NextCursor` 与 `OmittedBytes`。
- **`PlanMode` + `ExitPlanModeTool`**：计划模式照 dsh 实现——专用 `exit_plan_mode`
  工具**阻塞**等审阅，批准后模型在同一轮继续；计划是完整 Markdown 文档（须有标题），
  经 `AskUser` 通道带 `intent.kind=plan-review` 送出。
- **`FileReferenceIndex`**：`@file` 补全。只返回工作区内的相对路径、不读文件内容
  （dsh 契约原话）；按深度/长度/字典序稳定排序；不越出工作区、跳过噪声目录。
- **`SessionGoal` + `create_goal` / `get_goal` / `update_goal`**：跨轮次的完成判据。
  四阶段（active / paused / blocked / complete）、修订号乐观并发、轮次上限。
  **blocked 要跑满 3 轮且必须给出原因**；一个会话只能有一个进行中的目标。
  **不做自动续轮**——目标只记录状态，要不要开始下一轮由人或宿主决定。见 D-33。
- **`SubagentRegistry` + `subagent` / `subagent_list` / `subagent_result`**：
  把自包含的任务委派给子 agent 去做。**子 agent 不共享当前对话的上下文**——
  中间过程留在子上下文，只有结论回到主对话。启动立即返回 id，用
  `subagent_result` 取结果（还在跑时返回 `running=true`，不要空转轮询）。
  深度上限 3，到上限时**装配期就不给子 agent 注册这个工具**（防递归失控）；
  并发满时拒绝而不是排队。
- **`ISessionProjection<T>` + `SessionProjector` + `TurnOutlineProjection`**：把会话日志
  折叠成宿主可直接读的状态（纯同步 fold）。目前一个单元：**轮次大纲**——
  每一轮用户问了什么、模型答了什么，配 `dougong --outline <会话>`。
  契约要点：无关记录必须返回**同一引用**（否则每次工具输出都重绘）、
  草稿与已完成项分开（合并会让一轮显示成两条）、被打断的轮按空回答收尾。
- **`OutboundHttp`**：统一的出站 HTTP 客户端构造。读 `HTTPS_PROXY` / `HTTP_PROXY` /
  `ALL_PROXY` 与 `NO_PROXY`。（注：`HttpClient` 默认**会**读这些变量——
  本类的作用是让"代理是否生效"可观察、并保证非法值时不直连。）
  **非法代理值会让请求失败而不是悄悄直连**——流量必须走代理时，直连是安全边界问题。
  四个客户端构造点（主连接器、`/model`、`--doctor`）全部接入，代理配置问题会经
  `Log.Warning` 报出来（此前是静默的）。
- **`PermissionPresets` + `PresetApprover`**：把审批策略打包成具名档
  （`interactive` / `unattended`），`/permission` 切换、`/permission <键>` 生效。
  `custom` 是派生值、不能选。**`unattended` 仍然拒绝"未知权限"的工具**——
  它少按几次确认，不是取消"不知道自己会碰什么就别动手"这条底线。
  **只打包审批一维，不含沙箱**——我们没有沙箱，描述里如实写明。
- **`RepeatToolReminder`**：检测同一调用被连续重复，并给模型一条提醒。
  **只提醒，不阻止**；按"连续相同（工具 + 完整参数）"计数，默认在第 3/5/8 次提醒；
  `todo_write` 等透明工具既不计数也不清零；判定用完整参数、提醒里引用参数截断到 500 字。
- **`IToolInterceptor` + `ToolInterception`**：工具执行前的类型化拦截点。
  三态决策（`Approve` / `Ask` / `Deny`），多个拦截器最严者胜并在第一个 `Deny` 处短路；
  在审批之前执行，被拒的调用不产生审批项；`Ask` 无审批器时按拒绝处理。
- **`ToolCallOutcome.RejectedByInterceptor`**：与"审批未通过"分开的终态。
  追加在枚举末尾（插在中间会让其后成员的数值 +1，而它们被序列化进日志）。
- **`ToolApprovalRequest.InterceptionReason`**：拦截器要求确认时的理由，
  经审批请求送达审批器。
- **`SkillDiscovery` + `skill` 工具**：按需加载本地技能说明。两种形态
  （`<name>/SKILL.md` 与 `<name>.md`），三个根按 rank 合并（项目级压用户级），被遮住的同名来源以**来源标签**写进目录（不含路径），
  只把名字与描述注入对话、正文由模型按需加载。`disable-model-invocation: true`
  的技能既不出现在目录里、也不能被工具加载。根位置：`<项目>/.dougong/skills`、
  `<项目>/.agents/skills`、`<dougong home>/skills`。
- **`WorkingDirectory` + `working_directory` 工具**：会话内换目录。原始项目与有效目录
  分开——相对路径跟着有效目录走，**写权限边界仍是原始项目**；已有的持久 shell
  与后台作业保持自己的目录。目录变更存会话旁的
  `<session>.jsonl.cwd`（只追加），重开会话可恢复；目录消失时退回原始项目。
- **`LocalFileSystem.UseDirectory` / `LocalShellExecutor.UseDirectory`**：接缝的根
  不再是构造时固化的字符串。这是换目录能生效的前提。
- **`MessageFeedback` + `JsonlMessageFeedbackStore`**：消息级正负反馈，带七个分类与
  可选备注。按日志序号（`RecordSequence`）定位被评价的消息，严格版本守卫、
  删除留墓碑。**不进会话日志、不进模型上下文**——存会话文件旁的 `<session>.jsonl.feedback`。

### Changed

- **`SessionComposition` 实现 `IDisposable`**：释放后台作业注册表。
  不释放会留下孤儿进程——用户看到的是"关掉了会话但 CPU 还在转"。
- **REPL 的清理路径统一**：`/exit` 与 EOF 现在走同一个 `finally`。
  此前只有 `/exit` 清理，Ctrl+D 直接退出会漏掉 MCP 客户端与内核宿主
  （既有缺陷，本次顺带修）。

### 已知限制

- **作业不持久化**：活在进程内，程序退出就没了。把进程内句柄落盘再恢复
  是不可能的——重启后那些子进程已经不存在。
- **进程树结束未完全验证**：代码显式传 `Kill(entireProcessTree: true)`，
  但 Windows 上构造不出可靠的"父活子活"场景（`cmd /c` 不派生子进程，
  `start /b` 产生的是有意分离的进程）。检查因此在 Windows 跳过，
  只在 POSIX 用""心跳文件观察""真验。见 `porting-differences.md` D-19。
- **消息反馈不写进会话日志**：dsh 把它作为日志事件（`feedback/message-put`）。
  我们不这么做，因为**加新记录类型会让旧程序在 `Enum.Parse<StoreRecordKind>`
  抛异常、整个会话打不开**。代价是反馈不随会话文件一起分发，需要单独带走
  `<session>.jsonl.feedback`。见 `porting-differences.md` D-24。
- **代理凭据仍写在环境变量里**：支持 `http://user:pass@proxy`，但那种写法会把密码
  带进配置与环境变量。优先用不带凭据的代理地址 + 系统凭据。
- **不做代理自动探测**：只读环境变量，不猜常见端口——流量去向不该猜。
- **`web_fetch` 与模型列表探测现在走 `OutboundHttp`**：此前各自 `new HttpClient`，
  绕过代理——症状是企业环境里这两个功能单独超时，而模型 API 正常。
- **技能 frontmatter 超过 4 KiB 时该技能会被跳过**（此前会当成"没有开关"，
  导致 `disable-model-invocation: true` 静默失效）。跳过会输出诊断。
- **会话目标不落盘**：状态活在进程内，重开会话就没了。目标的寿命本来就是
  "这一次会话"——跨会话的目标是另一件事（那更像待办清单）。见 D-33。
- **子 agent 只有"空历史"一种**：没有 fork（继承父历史）、没有完成后继续对话
  （continuation）、没有 `send_message` 中途 steering 与 `interrupt_agent`。
  也只有一次性生命周期——跑完就丢，不可恢复。见 D-32。
- **会话投影只做了轮次大纲**：没有分层注册表，也没有 `permissions`、`skill catalog`
  等其它投影单元——它们的消费者还没出现。**每次从头折叠，不做增量缓存**。见 D-31。
- **权限预设不含沙箱维**：dsh 的预设是"沙箱模式 + 审批策略"两件套，我们只有审批。
  因此键名刻意不用 dsh 的 `workspace-write` / `danger-full-access`——那两个名字在
  描述沙箱范围。见 D-29。
- **预设选择不持久化**：重开会话回到默认档（安全的缺省）。多对一时分不清用户选的是哪个。
- **重复提醒没有 include/exclude 配置**：透明工具是固定集合（`todo_write`、
  `working_directory`、`skill`）。等出现"某个工具不该被算进去"的具体案例再加。见 D-28。
- **拦截钩子不兼容 Claude Code / Codex 的 `hooks.json`**：只做类型化拦截点这一本体，
  不做外部配置桥接。也**不做入参重写**（`updatedInput`）。见 D-27。
- **只做了 `tools/pre-execute` 一个点**：`agent/pre-step`、`tools/post-execute`、
  `agent/turn-stopping` 要先有对应的接缝才能拦。见 D-27。
- **技能没有分层注册表**：四个固定根、同名按 rank 先到先得，被遮住的会列出来。
  支持运行时注册与热失效要等 agent preset 与插件入口出现。见 D-26。
- **换目录不影响已启动的进程**：持久 shell、后台作业、之前起的命令都保持它们
  自己的目录。这是 dsh 的语义，也是唯一能推断"我在哪"的形态。见 D-25。
- **文件工具的资源互斥键改按会话目录解析**（原先是进程 CWD）：从其它目录启动或
  换过工作目录时，同一个文件会得到两个键、互斥失效。新增
  `FileResourceKeys.ForPath(JsonElement, string?)` 重载与 `IFileResourceKeyOwner`。
- **`SkillCandidate` 与 `SkillSummary` 删除了三个未被读取的字段**
  （`Root`、`Path`、`RootPath`）——同一事实存两处，改一处漏一处不会报错。
- **`RepeatToolReminder` 的 `argumentsPreviewChars` 传入非正数现在会抛异常**：
  此前会静默回退到默认值 500。本类的原则是"配置错就炸"，阈值那一半一直是这样，
  预览上限那一半漏了。
- **反馈的并发保证是单进程的**：同一会话由调用方保证只有一个写入者。
  多进程同时写会让版本校验失去意义——两边都读到旧版本、都以为自己改的是最新值。

## [0.1.16-alpha.1] — 2026-11-02

**P1 九项能力落地：工作区指令、时间上下文、重试、spill、会话搜索与标题、
REPL 提问、Web 抓取、改动清单。**

### Added

- **`WorkspaceInstructionsSection`**：读 `AGENTS.md` / `CLAUDE.md` 进系统提示。
  两条链（`~/.dougong` 与工作区）、内容去重、超预算截断不切坏 UTF-8。
- **`TimeContext`**：往对话注入当前时间、时区偏移与上条消息间隔。
  user 角色、默认最小间隔 10 分钟。**默认开启**，`DOUGONG_TIME_CONTEXT=0` 关闭。
- **`RetryPolicy` / `RetryClassifier`**：模型请求失败后重试。
  只重试瞬时类（408 / 429 / 5xx / 超时 / 网络）；**已向宿主交付过增量后不重试**；
  指数退避 + 抖动；`Retry-After` 优先但有上限。
- **`AgentEvent.RetryScheduled`**：退避前发出，带次数与原因。
- **`AgentPhase.Retrying`**：退避期间的状态阶段（与 `Thinking` 分开——
  前者是"刚刚失败了"，后者是"正常的等待"）。
- **`SpillStore`**：被截断的工具结果原文落盘到工作区 `.dougong/spill`，
  标记里给出相对路径，模型用已有的 `read_file` 取回。
- **`SessionSearch`**：扫会话 JSONL 按文本搜索。只搜用户输入与模型回复，
  **工具参数与结果不参与**（否则命中会变成噪音）。
- **`SessionTitle`**：从首条用户输入推导会话标题。**不写入会话日志**
  （加记录类型会让旧程序读不了新会话）。
- **`AskUser`**：提问的语义层（问题形状校验、schema 构造、四态结果）。
  ACP 与 REPL 共用；`Dougong.Acp` 里的旧类型保留为 `[Obsolete]` 别名。
- **`ConsoleElicitationTool`**：REPL 侧的 `ask_user`——逐题顺序问答。
- **`WebFetchTool`**：抓取 http/https 链接并转纯文本。不执行 JavaScript。
  **默认关闭**，`DOUGONG_WEB_FETCH=1` 打开。
- **`WorkspaceChanges`**：从会话日志推导每轮改了哪些文件。

### Added（CLI）

- `dougong --search <关键词>`：在会话历史里搜索，命中带会话标识与序号。
- `dougong --changes <会话>`：列出每轮改了哪些文件。
- `dougong --list` 现在带标题列。
- **`--list` / `--search` / `--changes` 不再要求 provider 配置**：
  密钥过期时也能用来找回会话。此前 `--list` 在 provider 检查之后，用不了。

### Changed

- **`--help` 补全默认关闭能力的说明**（`DOUGONG_WEB_FETCH` / `DOUGONG_TIME_CONTEXT` /
  `DOUGONG_SPILL`）。
- **`GlobTool` 的噪声目录包含 `.dougong`**：spill 文件不再出现在搜索结果里。
- **`ToolResultLimits.Clamp` 新增 `spillPath` 重载**：标记里给出原文取回路径。
- **`UsageFailureKind` 文档更正**：它不是"不用于重试决策"，重试分类另有
  `RetryableFailure`（两件事分开）。

### Fixed

- **首次模型请求的异常不再冲出迭代器**：`GetAsyncEnumerator` 原先在 try 之外，
  而 `HttpClientChatClient` 是 async 迭代器，状态码检查发生在第一次 `MoveNext`
  里——所以 429/503 抛在"读流第一帧"，那时旧写法会让宿主看到裸异常而不是
  `RunFinished(Failed)`。
- **`Retry-After` 链路接通**：策略层会用它、分类器能读它，但连接器从没往里写。
  现在连接器把响应头写进 `Exception.Data`。
- **`--doctor` 指令文件检查**：两个目录相同时不再把同一文件列两次。
- **会话标题区分"读不到"与"无标题"**：前者意味着"这里有会话但打不开"，
  值得去查权限。

### 已知限制

- **Web 搜索未做**：只有抓取。搜索需要第三方 provider 与 key。
- **改动清单看不到 shell 与手动改动**：来自日志的写工具参数，命令是自由文本。
- **无 `present` 工具**：模型不能主动声明交付物。
- **LSP 导航未做**：见 `docs/porting-differences.md` D-10。

## [0.1.15-alpha.1] — 2026-11-01

**统一用户数据根目录；用户偏好进配置；安全开关冻结；doctor 不再误报。**

### Breaking

- **删掉三个单项路径变量**：`DOUGONG_PROVIDER_CONFIG`、`DOUGONG_CREDENTIALS`、
  `DOUGONG_SESSION_DIR`。改用单一的 **`DOUGONG_HOME`**（默认 `~/.dougong`），
  改一个变量整根搬走。
- **`DOUGONG_MEMORY` 不再接受路径**。它只能是布尔（`1`/`true`）；
  想换记忆位置用 `[preferences] memory_dir`。
- **`ProviderConfigFile.DefaultPath` 行为变化**：不再读 `DOUGONG_PROVIDER_CONFIG`，
  改由 `DougongHome.ConfigPath` 派生。

### Added

- **`DougongHome`**：用户数据根目录的唯一解析入口。照 dsh 的 `dsh-home-paths`：
  单一入口、空值当未设置（`DOUGONG_HOME=""` 不会解析成当前目录）、
  `Describe()` 符号化（输出 `~/.dougong` 或 `$DOUGONG_HOME`，绝不输出绝对用户路径）。
- **`[preferences]` 配置段**：`shell` / `memory` / `show_reasoning` /
  `memory_dir`。用户设一次就常驻，不必每次 `export`。
  环境变量保留为临时覆盖（开关有"我这次想关掉"的语义，密钥没有）。
- **`SecuritySwitches`**：安全开关在进程启动时冻结。照 hermes 的 `tools/approval.py`
  （它在导入时读定 `HERMES_YOLO_MODE`，注释说明每次读环境变量会让进程内的任何技能
  改掉它并绕过全部审批）。
- **`UserPreferencesFile`**：偏好的读写；保存时保留文件里其他段
  （整体重写会把用户配的 provider 全冲掉）。

### Fixed

- **记忆默认位置在两个入口不一致**。此前从传入的 `sessionDirectory` 推导，
  而 REPL 传 `<home>/sessions`、ACP 传 `<workspace>/.dougong` ——
  同一功能落在 `<home>/memory` 与 `<workspace>/memory` 两处，两边都不报错。
  现在只由 `DougongHome` 决定。
- **`--doctor` 把工作区只读判为"无法正常启动"**。实测在 `C:\WINDOWS\system32`
  下启动完全正常——能对话、能读文件、状态全写 `~/.dougong`，只有写文件工具受限。
  降为警告。hermes 更彻底：全部源码没有一处检查启动目录可写性。
- **`--doctor` 的 provider 连通性只读环境变量、不看配置文件**。
  用配置文件配好的用户永远看到"跳过（配置不完整）"，而实际能对话。
  改用与启动完全相同的 `TryResolve` 路径。
- **`--doctor` 的上下文压缩同样只看环境变量**：doctor 说"未启用"，
  启动时说"窗口 1048576"，同一配置两处结论不同。

### 自举防护

`shell` 一旦开启，模型能用 `echo 'shell = true' >> ~/.dougong/config.toml`
给自己永久授权。冻结让这个写入**要等用户主动重启**才生效——
而重启是用户的行为，不是模型的。

`preference` 套的 `security-switch-freezes-in-process` 专门钉这条；
负控把它改成每次读取会报"自举漏洞"。

## [0.1.14-alpha.1] — 2026-10-31

**密钥不再走环境变量：改成"填一次，存本机"。**

### Breaking

- **`ApiKeyEnvironmentVariable` → `ApiKeyName`**（`ChatProviderConfig` /
  `ProviderCatalog.ProviderPreset` / `ProviderPresetData`）。
  它现在指向**本机凭据文件的条目名**，不再指向环境变量。
- **配置文件字段 `key_env` → `key`**。语义同步改成"条目名"。
  旧配置的 `key_env` 会被当作未知字段报错——**开发阶段刻意不静默忽略**，
  以免带着一个不生效的字段继续跑。

### Added

- **`CredentialFile`**：本机凭据文件（`~/.dougong/credentials`，POSIX 上 0600）。
  这是密钥的**唯一来源**。参考的四个项目全部这么做：
  pi/pi.net 用 `~/.pi/agent/auth.json`、dsh 用 `~/.dsh/.credentials.yaml`、
  hermes 用 `~/.hermes/.env`——**没有一家用 OS 凭据管理器**，
  dsh 的 README 自己写着 "an OS-keychain provider is deferred … none is shipped"。
  可用 `DOUGONG_CREDENTIALS` 覆盖路径（测试隔离用）。
- **`SecretPrompt`**：掩码输入（`Console.ReadKey(intercept: true)`，逐字符回显 `*`）。
  非交互环境（管道、CI）自动退回读一行。
- **`ChatProviderConfig.ApiKey`**：内存内联密钥，供 `DOUGONG_PROVIDER_*`
  那条"临时试一个端点"的通道用，不参与任何序列化。

### Removed

- **`key` 字段的环境变量回退**。环境变量不是一种存储——它随终端会话消失，
  会导致两种难查的故障：残留旧值悄悄盖过用户填好的密钥；换了终端就"配过却失效"。
  密钥只有一处权威来源，问题就只有一个方向。
  CI 需要注入密钥时走 `DOUGONG_PROVIDER_*`（整套 provider 覆盖），
  或写 `DOUGONG_CREDENTIALS` 指向的文件。

### Changed

- **`dougong model` 直接收密钥**，不再打印 `export XXX_API_KEY=...`。
  参考的四个项目全都提供交互输入，没有一个要求用户 export——
  那要求用户知道在哪设、每次开新终端重设、Windows 上还要分清
  PowerShell 与 Git Bash。现在填一次即可。
- 密钥已存在时**不再追问**"要换吗"：重跑 `model` 通常是改 provider 或模型，
  每次都多一步会让交互步骤随状态变化。

## [0.1.13-alpha.1] — 2026-10-31

**补齐模型目录的载荷。`0.1.12` 里那个事件是残缺的，而且从未被验证过。**

### Fixed

- **`ModelsListedEvent` 缺 `Providers` 与 `CurrentModelId`**。客户端因此拿不到
  "哪些 provider 可用"，也标不出"现在用的是哪个"。
  `Providers` 是必需字段（`required`）而不是可空：可空会让"服务端真的没有 provider"
  与"旧版服务端不知道该字段"混在一起，而客户端无法区分。
  `CurrentModelId` 保留可空——那里的 null 有确切含义（用户还没选模型）。

  **为什么之前没发现**：这个事件在 SDK 里只登记过判别器，从未被构造或消费。
  有类型不等于被验证过。现在 `host-protocol` 套新增三项检查钉住载荷完整性，
  其中一项从**手写的线协议文本**解析——对象往返只能验证序列化配置对称，
  抓不到"服务端构造时漏填"。

## [0.1.12-alpha.1] — 2026-10-31

**编码 agent 成立：搜索、编辑、超时、命令策略；宿主可扩展协议类型。**

### Added

- **`GlobTool` / `GrepTool`：按文件名与按内容搜索**。建在 `IFileSystem` seam 上，
  不打包 ripgrep——沙箱或远程实现将来也能用。限深 12 层、默认跳过
  `node_modules` 等噪声目录、扫描量与匹配数有上限，**超限一律如实报告**
  （静默停下会让模型以为"没有匹配"）。
- **`EditFileTool`：按内容替换**。要求 `old_string` 在文件里**唯一出现**，
  出现多次即拒绝并说明次数——猜一处替换会一次改坏多处，而模型看不出改了什么。
  走版本守卫写，防"读到之后文件被外部改动而写回时冲掉"。
- **`ToolExecutionPlan.Timeout` + `ToolDispatcher.DefaultToolTimeout`**：工具执行上限。
  逐工具声明优先于默认值（`read_file` 毫秒级、`shell` 可能数分钟，一个全局值必然两难）。
  `TimeSpan.Zero` 表示不限制。
- **`ToolCallOutcome.TimedOut`**：超时是独立终态。**刻意不合并进
  `CancelledDuringExecution`**——取消是"用户不想做"，超时是"这次太慢"，
  宿主对两者该做的事相反。它属于"已执行"：工具启动过，副作用可能已发生。
  超时后等待工具停下的宽限期是 2 秒；超过就报"无法确认它是否还在运行"，
  而不是谎称"已中止"（后者意味着副作用没发生，而那是假的）。
- **`ShellCommandPolicy`**：shell 命令策略层。拦磁盘级破坏、凭据读取、`cd` 越界。
  **不是沙箱**：拒绝消息明确写明这一点——宣称已沙箱而只是模式匹配，
  会让用户放松审查，比不做更危险。
- **`SystemPromptBuilder` + `ISystemPromptSection`**：系统提示分节注册表。
  纪律按**实际注册的工具集**取舍（没装 `edit_file` 就不说"用 edit_file"）。
- **`HostProtocolContract.RegisterDerivedType<TBase>` + `RegisteredExtensions`**：
  宿主可给自己的派生类型登记判别器。`[JsonDerivedType]` 必须挂在基类上，
  而基类在 SDK 程序集里——没有这个口，宿主只能自建一份 `JsonSerializerOptions`，
  而那正是"两侧配置不一致"的入口。
  基类由**泛型参数显式给出**，不靠反射猜：猜错时类型挂到错误的多态根上，
  序列化不走、反序列化不识别，两端都不报错。
- **`ToolArguments`**：工具参数读取的统一入口。

### Changed

- **系统提示现在真的会发出去**。此前 `SystemPrompt` 只参与 token 统计，
  实际请求里一个字都没有——报告说"提示占 1200 token"，模型没收到任何纪律。
  现在由 `BuildRequestMessages` 拼在消息列表最前。
- **`ShellTool` 新增带 `workspace` 的重载**，原签名保留。不带工作区的重载
  不知道根在哪，因此**拒绝任何改变目录的命令**，而不是拿进程当前目录冒充。
- **工具缺参数时错误消息统一**。此前 `GetProperty("x").GetString()` 缺字段抛
  `KeyNotFoundException`，消息是英文 `The given key was not present in the dictionary.`，
  模型读不出缺哪个参数；且 `edit_file` 返回中文失败结果、其它抛异常，
  同一类问题两种形态。
- **终端显示宽度按码点算**。此前按 `char` 遍历：`👨‍👩‍👧‍👦` 是 11 个 `char`、
  算成 11 格（真实 2 格），截断还会切出孤立高代理，终端渲染成 `�`。
  三份手抄的宽度表合并为 `DisplayWidth`。有意偏宽不偏窄——
  偏窄会写满最右列触发折行，布局崩坏。

### Fixed

- **`ConversationItem.At` 默认取 `DateTimeOffset.Now`**（协议层）。
  缺字段时两端各自取自己的"现在"：客户端拿到的是收包时刻，不是产生时刻。
  跨进程时间戳可能颠倒、界面按时间排序错序，**且没有任何报错**。改为 `required`。
- **`ShellTool` 走 executor 构造时工作区取错**：用了
  `Environment.CurrentDirectory`（进程启动目录），不是会话工作区。
  命令策略用它判 `cd` 越界，取错会让守卫拦错地方。

### Docs

- **新文档 `porting-differences.md`：差异台账**。每条 `✅` 声称必须指向一条
  能跑的检查**并写清怎么证明它会失败**；每处与 dsh/pi 的有意偏离要写明
  "哪不一样 / 为什么不跟 / 方向意味着什么 / 什么条件下重新考虑"。
  三条 CI 检查强制它。
- 移植的验收标准改为**问三问**而非背题单：这项能力对外暴露出什么 /
  改一行内部实现哪一项会变而编译仍过 / 怎么破坏它检查才红。

## [0.1.11-alpha.1] — 2026-10-31

**文件与命令执行的 seam、宿主契约包、上下文占用事件。**

### Added

- **新包 `Dougong.HostProtocol`：宿主契约**（35 个类型，零依赖）。
  触发条件变了：此前评估"不抽"是因为只有一个消费者；开源 + web 在计划中
  之后那变成"第二个消费者"。
  包里刻意不含工作区浏览（服务 UI 形态）与鉴权（那是行为不是类型）。
  `HostProtocolContract.Version` 存在但协商未实现，源码注释写明。
- **`IFileSystem` + `LocalFileSystem`**：文件能力的可替换 seam（原子写 + 版本守卫）。
  文件工具从 CLI 搬到 SDK，两入口共用同一实现。
- **`IShellExecutor` + `LocalShellExecutor`**：命令执行的可替换 seam。
  换沙箱只换实现，工具不改。
- **`ContextUsageReported` / `UsageReported`**：上下文构成估算与真实用量分成两个事件。
  前者是估算不能对账，后者是 provider 回报可以对账；混用会让成本统计出错。
- **`DOUGONG_REQUEST_OUTPUT_RESERVE`**：单次请求的输出预留（原 `DOUGONG_MAX_OUTPUT_TOKENS`，
  语义从"模型容量上限"改为"请求预留"）。

### Changed

- **`ContextLimits` / `CompactionInput` 的 `MaxOutputTokens` → `RequestOutputReserve`**。
  一个字段混了"模型输出容量上限"与"单次请求预留"两个概念，kimi-k3（1048576/1048576）
  因此算出负预算、应用起不来。项目无外部调用者，直接改名不留别名。
- **预设表恢复上游真值**：此前为了让旧公式不崩，输出上限被收敛到上下文的 25%
  （kimi-k3 被写成 262144，是编的值）。概念拆开后不再需要。
- **`ShellTool` 接受 `IShellExecutor`**；原 `ShellTool(string workspace, ...)` 保留。

### Fixed

- **预设表 52 条模型装不下输出**（kimi-k3、doubao、grok-4.5）。
  根因是 `limit.output` 被当成"单次回复上限"，而它是"输出方向容量上限"。
- **配置文件里的 `context_window` / `max_output_tokens` 在 CLI 不生效**：
  装配只读环境变量，运行时用常量 4096。桌面端读配置、CLI 读常量，
  同一个文件在两边算出不同预算，而两边都不报错。
- **CI 依赖未声明的 Python**：自检调用 `python` 启动核对脚本，
  而 ubuntu-latest 只有 `python3`。改成纯 C# 实现。
- **CI 的基线校验漏了新包**：漏一个不报错，只会让那个包悄悄没有基线保护。

### Docs

- `dsh-capability-gap.md` + `dsh-capability-progress.md`：dsh 236 个包的能力全景、
  逐项状态（91 项）与实现方式对照。
- `architecture.md` §0：参考项目分工——数据找 models.dev，行为找 pi，
  契约措辞找 dsh，交互找 hermes，C# 写法找 pi.net。
- `compat-policy.md` §7.1：明确 0.x 不做会话兼容。

## [0.1.10-alpha.1] — 2026-10-30

**修一个会让应用无法启动的数据缺陷，并把配置里的预算真正接通。**

### Fixed

- **预设表里 52 条模型的输出上限 ≥ 上下文窗口，会让应用起不来**。
  `kimi-k3` 是 1048576/1048576、`doubao` 是 256000/256000、`grok-4.5` 是 500000/500000。
  照抄后 `ctx - out - 512 <= 0`，`ContextLimits.Validate()` 抛异常，
  而用户看到的报错是"上下文窗口配置不可行"——完全看不出是预设数据的问题。

  **根因不是上游数据错，是我把字段语义理解错了**：models.dev 的
  `limit.output` 是"输出方向的**容量上限**"，不是"单次回复该配多少"。
  dsh 的措辞更准确：`contextWindow` 是 "Maximum **combined** request and
  response context"——输入输出共享那一个窗口。

  修法三层：
  1. **生成期收敛**（`SafeOutputLimit`）：输出不超过上下文的 25%，
     且保证 `ctx - out - 512 > 0`。不改 `context`——那是实打实的事实。
  2. **生成后自检**：任何越界组合直接拒绝写文件，避免以后被 `CORRECTIONS` 改坏。
  3. **解析期拦截**：用户手写的越界值在解析时报错，点名两个数字、算出差值、
     说清怎么改。此前是装配期抛异常，那时应用已经起不来了。

- **配置文件里的 `context_window` / `max_output_tokens` 不生效**。
  `dougong model` 把能力表里的值写进配置，首页与 `/status` 也显示它，
  但 CLI 装配只读环境变量，运行时用的是常量 4096——用户看到 1M 上下文，
  实际按另一个数算。更糟的是桌面端读配置、CLI 读常量，同一个文件在两边
  算出不同预算，而两边都不报错。

  现在取值优先级：**provider 配置 > 环境变量 > 默认值**。配置文件是用户的
  持久选择，不该被临时变量顶掉。

- **首页横幅读环境变量而不是配置**：`/status` 读装配后的真实值、横幅读环境变量，
  两处打架。现在统一。

### Added

- **`DOUGONG_MAX_OUTPUT_TOKENS`**：临时覆盖输出上限，不必改配置文件。

### Docs

- **`architecture.md` 新增 §0「参考项目：谁在哪方面权威」**。
  这一轮踩到的坑都源于只参考了一家：先只看 pi.net（二次移植快照），
  后来才有 models.dev 与上游 pi；做推理强度时只看 pi，没对照 dsh 的类型契约，
  结果把 `limit.output` 的语义理解错了。

  现在写清分工：**数据找 models.dev，行为找 pi，契约措辞找 dsh，
  交互找 hermes，C# 写法找 pi.net**。同一问题两家冲突时，先看谁给了解释。

### Changed

- **拆开"输出容量上限"与"单次请求预留"两个概念**。
  `ContextLimits.MaxOutputTokens` 改名为 `RequestOutputReserve`，
  `CompactionInput` 的第三个参数同步改名。

  **为什么必须拆**：一个字段承担了两个含义完全不同的数——
  - **模型输出容量上限**（models.dev 的 `limit.output`）：这个模型最多能吐多长，
    可以是 1048576，与上下文窗口同大（`kimi-k3` 就是 1048576/1048576，
    那是"输入输出共享这一个窗口"）。
  - **单次请求预留**：这一次调用准备让模型写多少，通常是几千 token。

  预算公式 `窗口 − 输出 − 预留` 用的是后者，而之前传的是前者。
  `kimi-k3` 因此算出 `1048576 − 1048576 − 512 = −512`，装配期抛异常、
  **应用无法启动**，用户看到的报错是"上下文窗口配置不可行"——
  完全看不出是我们把两个概念混了。

  与 dsh 的对应：它的 `reservedCompletionTokens` 就是"单次请求预留"，
  取自请求真正发的 `max_tokens`，不是模型容量。

- **预设表恢复上游真值**。此前为了让旧公式不崩，生成脚本把输出上限
  收敛到上下文的 25%（`kimi-k3` 被写成 262144，这是编的值）。
  概念拆开后不再需要，现在如实等于上游给的容量上限。

- **`DOUGONG_MAX_OUTPUT_TOKENS` 更名为 `DOUGONG_REQUEST_OUTPUT_RESERVE`**，
  语义随之明确：它调的是单次请求预留，不是模型容量。

- **解析期校验改判据**：从"窗口减去输出容量后为正"改成"窗口本身能容纳固定预留"。
  输出容量等于甚至大于窗口是**合法**的，此前会被误判为配置错。

**推理强度终于能发到端点上了。**

### Added

- **三种协议各自翻译推理强度**。此前能力表里有档位映射（662 个模型中带
  `reasoning_options` 的都生成了），但 `BuildBody` 不读它——用户设了档位
  **不会发出去**，静默无效果，正是我们一直在防的那类问题。

  现在按各家实际结构发：

  | 协议 / 家 | 请求体形状 |
  |---|---|
  | OpenAI 官方 | `reasoning_effort: "high"` |
  | DeepSeek / Kimi | `thinking: {type:"enabled"}` + `reasoning_effort` |
  | 智谱 GLM | `thinking: {type:"enabled", clear_thinking:false}` + `reasoning_effort` |
  | 通义千问 | `enable_thinking: true` + `reasoning_effort` |
  | OpenRouter | `reasoning: {effort: "high"}`（嵌套对象） |
  | Anthropic 预算制 | `thinking: {type:"enabled", budget_tokens: N}` |
  | Anthropic 自适应 | `thinking: {type:"adaptive"}` + `output_config:{effort}` |
  | Responses | `reasoning: {effort: "high"}` |

  **为什么必须按形状分而不是只换字段名**：同样一个 high，各家要的是
  扁平字段、开关对象、嵌套对象或绝对 token 预算——用一个字段名表达不了。
  把档位词当 `budget_tokens` 发会 400（字符串给整数字段）。

- **`AgentPropertyKeys.ReasoningEffort`**：中性键，宿主写进
  `ChatOptions.AdditionalProperties`，连接器翻译成具体 provider 参数。
  和 `Reasoning` 一样用中性名——`reasoning_effort` / `thinking.type` /
  `enable_thinking` 都是某一家或某族的写法，写进 Agent 层就把这层绑死了。

- **`WireCompat.Thinking` 枚举与 `ThinkingLevelMap`**：
  - 默认 `ThinkingFormat.None`（**不发**）。发一个对方不认的字段，
    轻则静默忽略（用户以为生效了），重则 400 且看不出是哪个参数。
  - `ThinkingLevelMap` 里显式 `null` 表示该档位不支持，此时不发——
    而不是退化成"发一个相近的"。静默降级会让用户以为选的那个档位生效了。

### 关于验证状态

**结构已验证，端点兼容未验证。** 这两件事必须分清：

- 结构错（比如把档位词当预算发）是**必然 400 的硬错误**，由
  `wire` 套件的 `reasoning-effort-shapes` 逐条钉住——覆盖 10 种形状，
  且做了反向对照（故意改坏 `clear_thinking` 的值，断言确实变红）。
- 但**没有真实密钥逐家打通**，所以不声明"已验证端点兼容"。
  规则形态取自 pi 的 `api/openai-completions.ts` 与 `api/anthropic-messages.ts`，
  那是它在生产里跑出来的写法，但对我们自己仍未实测。

### Fixed

- **`AnthropicMessagesFormat` 加 `adaptiveThinking` 参数时保留了单参数重载**。
  直接加可选参数会改变方法签名（ApiCompat `CP0002`），外部按单参数调用时
  绑定会变。加重载既扩展了能力又没破坏旧签名。

## [0.1.9-alpha.1] — 2026-10-30

**协议自动推断、上下文三层回退、收录 Gemini/Mistral。**

### Added

- **协议三级推断**：显式 `wire_api` > 端点形状 > 默认 chat-completions。
  - `https://api.minimax.io/anthropic` 这种路径末尾带 `/anthropic` 的端点
    现在能自动认出是 Anthropic Messages。此前它会被当成 chat-completions
    发出去，拿到一个含糊的 404——而用户完全看不出是自己少写了一行 `wire_api`。
  - 精确匹配主机名而不是子串：`api.anthropic.com.attacker.test` 与
    `proxy.test/api.anthropic.com/v1` 都能骗过 `Contains`。
  - **不推断 openai-responses**：只有 OpenAI 官方主机确定用它，而官方主机在预设里
    已经写死 `wire_api`。对未知端点赌 responses 会让绝大多数兼容服务直接 404。
- **上下文三层回退**：配置显式写 > 内置表查到 > `FallbackContextWindow`（262144）。
  没有第三层时的结果是"上下文未知 → 压缩永不启用"，而长会话一定撞上 provider
  上限，那时报的是 provider 的原始错误，看不出是配置缺失。
  **取中位数而不是最大值**：填大的代价更糟（压缩永不触发，直到撞真上限才失败），
  填小只是多压几次，有代价但可恢复。
  - 界面上**区分事实与估计**：查到的显示"取自内置能力表"，
    回退的显示"⚠ 内置表未收录该模型，这是估计值"。一个看起来精确的错数字比"未知"更糟。
- **收录 `google` / `mistral`**（22 家、662 个模型）。两家都有 OpenAI 兼容端点
  （实测：Gemini 的 `/v1beta/openai/chat/completions` 报"缺 Authorization"
  而非路径不存在；Mistral 的 `/v1/chat/completions` 报 401），
  只是 models.dev 的 `npm` 标的是它们的原生 SDK 包名。

### Changed

- **修正表改为带出处的两列**（`source` + `why`），收录两条上游修正：
  - `gpt-5-pro` 输出上限 128000：models.dev 报 272000，那是输入子限额的重复值。
  - `claude-opus-4-6` / `claude-sonnet-4-6` 上下文 1M：官方文档支持 1M，
    models.dev 报 200K。不修则压缩在 200K 就触发，白白浪费一半窗口。
  - **`source` 区分 `pi`（上游结论）与 `self`（自己实测）**，两者排查路径不同。
  - **`why` 必须写机理，不能只写"某某这么写"**：没有机理的修正无法判断
    上游改版后是否还成立，那才是真正该自己重测的。
  - 缺 `source` 或 `why` 时生成脚本直接报错退出，不静默跳过。

### 为什么不学 dsh 把多 provider 外包给 pi-ai

dsh 只内置官方一家，其余靠 `dsh-llm-pi-ai` 接 pi-ai 目录——它在 Node 生态里，
pi-ai 是同语言可选包。我们在 .NET 里，`Pi.Ai` 虽在 NuGet 上，但：
- 它有自己的 `Pi.Ai.Api` 抽象，与 `IChatClient` 不兼容；
- 它依赖自研的 `Pi.Telemetry`（`architecture.md` §2.3 明确不学其形状）；
- 引入它等于把 `Dougong.Ai` 三种协议实现（约 1500 行，已实测验证）作废。

**我们做的是"外包数据、不外包运行时"**：从 models.dev 生成编译期常量，零依赖。
缺的从来不是"42 家的适配代码"，是"42 家的端点与能力数据"。

## [0.1.8-alpha.1] — 2026-10-30

**预设表改为从 models.dev 生成，模型能力自动带出。**

### Added

- **`ProviderPresets.g.cs`：20 家 provider、605 个模型的能力表**，由
  `scripts/sync-provider-presets.py` 从 models.dev 生成。此前是我手写的 19 家、
  零模型数据，被指出"glm、kimi、mimo、minimax 呢"——现在这些都在，
  且每个模型带上下文窗口、输出上限、推理字段名、推理档位。
- **`dougong model` 选完模型直接带出上下文与输出上限**，写进配置文件的
  `context_window` / `max_output_tokens`。这是能力表真正的价值：
  用户不知道 MiniMax-M3 是 1M 上下文，让他手填等于把可查的事实变成一道考题；
  填错的代价不对称——填大则压缩永不触发（撞上 provider 上限才失败），
  填小则过早压缩（历史被无谓摘掉），两种都不报错。
- **`ProviderCatalog.FindModelCapabilities`** 与 **`AllPresets`**：宿主
  （桌面端 ModelPicker）可以直接拿能力表渲染模型选择器，不必自己维护。

### Changed

- **数据源从 pi.net 改为 models.dev**。核实过三件事：
  - pi 的 `catalog/` 是它的加工层，不是事实来源（它自己的 README 写着
    `sources/models-dev.ts` normalizes the models.dev catalog）。
  - 它的 `baseUrl` 有 6/25 家是变量而非字面量（`baseUrl: BASE_URL`），
    正则解析拿不全，且上游一改写法就失效。
  - 它的 `compat` 里是私有枚举（`thinkingFormat: "zai"`），语义只有它自己懂；
    照抄进我们的 `WireCompat` 是错的——我们的开关是**字段名**，不是标签。
  - models.dev 反而更全：233 家、`interleaved.field` 直接就是推理字段名、
    `reasoning_options` 直接就是档位、`env` 直接就是密钥变量名。

### 加工层的三层处理

- **机械映射**：`limit` / `api` / `env` / `interleaved` 原样搬运，零判断。
  源哈希记在生成文件头部，出问题能追到是哪天的数据。
- **实测修正**：脚本里有一个 `CORRECTIONS` 表，**目前为空**。空着是正确状态——
  models.dev 会错（pi 源码里记着 `gpt-5-pro` 的输出上限被报成 272000，
  实际 128000），但我们还没有一次真实调用能证明哪条错。填进去的每一条
  都必须是自己测出来的结论，否则就是拿别人的实测冒充自己的验证。
- **明确不抄**：`promptCache` / `maxRequestBytes` / `inputLimits` /
  `zaiToolStream`——那些服务于 pi 自己的缓存与图片卸载策略，
  我们的运行时没有对应机制，抄过来是死字段。

### Fixed

- **写进配置的 `context_window` 读不回来**。向导显示 1M 上下文、
  文件里也写了，但解析器不认识这两个键，直接报未知键——压缩因此永远不会启用，
  而界面上刚显示过它。这类"显示的与文件里的不一致"是最难自查的一类错误。

### Breaking

- **`ContextLimits.MaxOutputTokens` → `RequestOutputReserve`**、
  **`CompactionInput.MaxOutputTokens` → `RequestOutputReserve`**、
  **`ContextLimits` 三参数构造的第二个参数语义随之明确**。
  项目还没有外部调用者，所以直接改名不留弃用别名——留一个语义错误的名字
  在公开 API 上，下一个人还会踩同一个坑。
- **`ProviderConfigWriter.UpdateProvider` 增加 `contextWindow` / `maxOutputTokens` 参数**；
  **`ChatProviderConfig` 增加 `ContextWindowTokens` / `MaxOutputTokens`**；
  **`ProviderPresetData` / `ModelCapabilities` 为公开类型**。ApiCompat 已检出并更新基线。
- **`ProviderPreset.ApiKeyEnvironmentVariable` 重新有值**：此前因预设不带密钥变量名
  而为 null，现在从 models.dev 的 `env` 字段取，不再靠猜。

## [0.1.7-alpha.1] — 2026-10-30

**内置 provider 从 3 家扩到 19 家。**

### Added

- **预设表补齐国内可用厂商**。此前只有 `openai` / `anthropic` / `deepseek` 三家，
  而 `glm`、`kimi`、`mimo`、`minimax` 这些国内实际在用的根本不在列表里——
  列表的作用就是"选得到"，选不到等于没有。
  - 国内（10）：`deepseek` `glm` `kimi` `kimi-intl` `mimo` `minimax` `minimax-cn`
    `stepfun` `qwen` `doubao`
  - 国际（6）：`openai` `anthropic` `gemini` `xai` `mistral` `groq`
  - 聚合 / 本地（3）：`openrouter` · `ollama` `lmstudio`（本地，无需密钥）
  - **每条都实测核对过端点**：各端点返回 401/403/404 而非 DNS 失败，
    说明主机与路径存在。写了但连不上的条目比不写更糟——用户会以为是自己配错了。
  - `minimax` 只提供 **Anthropic Messages** 兼容端点（路径里就带 `/anthropic`），
    不是 chat-completions。协议写错会得到一个含糊的 404，很难自查，所以单独标注。
  - 本地服务（`ollama` / `lmstudio`）的 `key_env` 为 null，表示不鉴权。
- **列表行显示主机名与密钥状态**：`glm  api.z.ai  密钥✓`。此前只显示名字与模型，
  用户不知道会连到哪里、也不知道密钥缺不缺。

### Fixed

- **`presets-are-data-only` 补上覆盖度断言**：`glm` / `kimi` / `mimo` / `minimax`
  等必须存在。防止以后列表又被"精简"回三家。

## [0.1.6-alpha.1] — 2026-10-30

**修 `dougong model` 的两个实测 bug，并补齐 Hermes 式的完整流程。**

### Fixed

- **选中未配置的 provider 后直接退出**。列表把内置预设（`anthropic`、`openai`）
  与配置里已有的项一起列出，但选到"还没有 <code>[providers.x]</code> 段"的那个时，
  写回直接报错结束——用户看到的是"还没输入模型名就退出了"。
  现在会新建那一段（端点、`wire_api`、`key_env` 取自预设，模型来自用户输入）。
  **把没配过的项列进菜单却不让选，等于把选择权给了用户又收回去。**
- **用户改过的端点没写进文件**。向导显示的 `base_url` 是用户输入的，
  但新建配置时仍写预设默认值——显示的地址和文件里的不一致。
  这种错误极难自查：配置看起来正常，只是连到了错的地方。

### Added

- **交互流程补齐到 Hermes 那条链路**：选 provider → 确认端点 → 确认密钥 → 选模型。
  - **端点**：显示默认值，方括号内回车接受。不说端点直接问模型名，
    用户不知道会连到哪里，而端点填错是最难自己发现的错。
  - **密钥**：说清需要哪个变量、当前有没有、怎么设；未设置时可选择"先跳过并继续"。
    **不在流程里收密钥值**——命令行键入的密钥会进 shell 历史，而进程也没法
    替父 shell 设环境变量，收下来只能写配置文件，那正好破坏"密钥不落盘"这条红线。
  - **模型**：先尝试从端点拉 `/v1/models` 列出可选项，拉不到再手填。
    手打模型名最容易错（`deepseek-chat` → `deepseek-chart`），而错误要到
    第一次对话才以 404 出现，看不出是拼写问题。拉取失败不算错误（很多端点
    不实现该接口），退回手填即可；输入不在列表里的名字会二次确认，
    否则拼错一个字母就成了一个"合法"的坏配置。

### Breaking

- **`ProviderConfigWriter.UpdateProvider` 增加可选参数 `baseUrl`**。
  签名变化改变方法绑定，ApiCompat 会报 `CP0002`；README 里说明了这是
  交互式端点覆盖所需。旧的 4 参数调用在源码层面仍能编译。

## [0.1.5-alpha.1] — 2026-10-30

### Added

- **`dougong model`：交互式选择 provider 与模型，写回配置文件**。
  列可选 provider（含密钥是否已设置），选一项、填模型名，然后写回
  `~/.dougong/config.toml`。也支持非交互形式：
  `dougong model --list`、`dougong model --set <名字> --model <模型> [--default]`。
  - **与 REPL 里的 `/model` 是两个东西**：那个只换本次会话的连接器，退出即失效；
    这个改配置文件，是持久决定。合成一个入口用户就分不清"刚才改的存没存"。
  - **写回保留注释**：配置文件是手写的，注释往往记着"为什么这么配"。
    所以走语法树改节点而不是整体重新序列化——后者会把注释、空行、字段顺序
    全丢掉。有对照验证（`model-command-preserves-comments`）逐条断言注释与空行数不变。
  - **配置有语法错时拒绝写回**，一个字节都不改。原文件坏了还去重写，
    会把错误固化下来，用户再也分不清是自己写错还是工具改坏。
  - 新建配置时从内置预设取端点，用户只需选 provider、填模型名。
    缺密钥当场提示（`export XXX='...'`），不等下次对话 401 才发现。
  - **不自动探测可用模型**：那要调 `/v1/models`，需要密钥与网络，各家返回形状还不统一。
    配模型是低频动作，一次真实的 404 比一个可能过时的列表更有用。

## [0.1.4-alpha.1] — 2026-10-30

**只改文档，无代码变更。**

### Changed

- **补上升级路径，修掉一个会踩到的坑**。此前文档只写了安装命令
  （带 `--version`），没有写升级；而 `dotnet tool update` 不带
  `--prerelease` 会报「找不到 dougong.cli」——这个报错是误导，包其实在
  nuget.org 上。真实原因是所有版本都带 `-alpha.N` 预发布标签，
  `dotnet tool update` 默认只在**稳定版**里挑；稳定版列表为空，于是说找不到。
  现在 `getting-started.md`、`README.md`、`README.en.md` 都写清了这一点，
  并注明**不要中途改成 `preview`**（SemVer 里 `preview` > `alpha`，
  改了之后所有后续 `alpha` 都会被判成降级、被工具拒绝）。
- **`troubleshooting.md` 新增 §3.2「找不到 dougong.cli」**，
  并重写 §3.1：原文还写着「缺少三个环境变量」，那是多 provider 之前的报错，
  已过期。同时补了一张配置报错对照表（`key_env` 写成密钥值、未知键、
  非法地址、`default_provider` 指向不存在的段、预设未填模型）。
- **自检套件数从 45 更正为 46**（新增的 `provider` 套件）。

### 为什么升版本号而不是复用在 0.1.3-alpha.1

`0.1.3-alpha.1` 已经发布到 nuget.org，包内容与本仓库 `374e766` 的构建产物
**哈希完全一致**。版本号一经发布就不能重用——继续在它下面改并打包，
推送会被 nuget.org 拒绝。`version-not-already-published` 这条自检就是拦这个的，
本次回归里它确实亮了，是正确的拦截。

## [0.1.3-alpha.1] — 2026-10-30

本版做两件事：把三处「配置错要到运行时才炸」的静默失效改成装配期失败，
并把压缩预算的判据收敛到单一来源；同时引入**多 provider 配置**
（配置文件为主、环境变量覆盖），密钥仍然只进环境变量。

### Added

- **多 provider：`ProviderCatalog` + `ProviderConfigFile` + `config.toml`**。
  ```toml
  default_provider = "deepseek"

  [providers.deepseek]
  base_url = "https://api.deepseek.com"
  wire_api  = "openai"
  key_env   = "DEEPSEEK_API_KEY"   # 变量名，不是值
  model     = "deepseek-chat"
  ```
  - **密钥策略不变，但配置文件终于可以存在了**。此前「密钥只从环境变量读」
    被实现成「没有任何配置文件」——两件事被绑在一起。现在配置里只放
    `key_env`（变量名），密钥值仍只从环境变量取，于是配置文件可以进 git、
    进备份、进日志。`key_env` 若写成密钥值会被**硬拒**并提示改写变量名；
    配套验证用唯一标记串跑完整 `--doctor`，断言输出与配置文件都不含它。
  - **环境变量 > 配置文件**，覆盖粒度是整个 provider（不是单个字段）。
    覆盖时配置文件里的其它 provider 保留，`/model` 列表不会凭空少一批。
  - **`DOUGONG_PROVIDER_CONFIG`** 可整体改配置路径。`GetFolderPath(UserProfile)`
    走操作系统 Known Folder API 且**不读 `USERPROFILE`**，没有这个开关就无法
    在不碰真实用户目录的前提下验证配置。
  - 内置预设 `deepseek` / `openai` / `anthropic`：**只有** `base_url`、
    `wire_api`、`key_env` 三个字段，**没有模型名**（同一端点的可用模型会变，
    写死会让用户拿到 404）。边界判据见 `goal.md` §3「反目标的边界」——
    这是端点地址表，不是 provider 矩阵。

- **`/model`：会话内切换 provider**。列全部 provider（含密钥是否已设置，
  **绝不显示值**），`/model <名字>` 切换。切换换的是连接器
  （`SwappableChatClient`）而不是重建运行时——重建会把内核租约、MCP 连接
  与排空状态一起拆掉。切换前同时检查模型名与密钥，**两条一起报**，
  避免用户补一条试一轮。只在本次会话有效，退出后回到 `default_provider`。

- **`ProviderCatalog.ProviderPreset` / `ChatClientFactory.TryResolve`**：
  配置解析的公开入口，宿主（桌面端等）可直接复用，不必各写一遍。

- **`ContextBudgetValidation.Check`：压缩预算校验的可展示结论**。
  返回 `ContextBudgetVerdict(IsUsable, IsEnabled, Detail, Hint)`，不抛异常。
  - **存在的理由是两个宿主各写一遍会漂移**。实测到的活样本：桌面端为了
    「配置错要在启动时炸」自己写了 `Validate()`，并在源码里硬编码了
    `const int overhead = 512;`——SDK 改默认值时那个副本**不会报错**，
    只会静默算出不同的预算。
  - 与 `ContextLimits.Validate()` 的分工：那个用于装配期硬失败（抛），
    这个用于诊断展示（返回结论）。**判据共享、控制流不同**，不是两份实现。
  - 窗口为 0 时返回 `IsUsable: true, IsEnabled: false`——
    「没配窗口 = 不压缩」是合法状态，不是错误。

- **`SlidingWindowCompactor` 的四个默认值改成公开常量**
  （`DefaultTriggerRatio` / `DefaultRetainRatio` / `DefaultPreservedHead` /
  `DefaultPreservedTail`），并暴露实例的 `TriggerRatio` / `RetainRatio`。
  宿主展示"当前策略"时只能读这里；此前它们只存在于参数表字面量里，
  宿主想看只能自己抄一份，而抄出来的副本不会随 SDK 改。

- **`DOUGONG_COMPACT_TRIGGER_RATIO` / `DOUGONG_COMPACT_RETAIN_RATIO`**：
  压缩比例的覆盖入口。此前的两个比例**无调用点、无环境变量**，
  用户被隐式默认（0.75 / 0.16）支配，既看不到也改不了。
  `/status`、首页与 `--doctor` 现在都报出当前策略。

- **`TokenBudget.DefaultOverheadTokens`**：预留量的单一常量。
  此前 `CompactionInput` 的参数默认值与 `ContextLimits.OverheadTokens`
  各写了一个字面量 `512`，加上宿主抄的那一份共三处副本。

- **`--doctor` 新增「上下文压缩」检查**：窗口装不下输出时报失败并给出
  可操作的数字（「把窗口调到大于 4660」），窗口值非正整数时也报失败
  而不是静默当成「未配置」——静默回退到不压缩最危险，用户以为开了。

### Changed

- **`--doctor` 的「provider 配置」改走 `ChatClientFactory.TryResolve`**，
  与 REPL / ACP 同一路径。此前各处各读一遍环境变量，自检说「没问题」
  而实际启动失败是必然会发生的事。现在报出：当前 provider、模型、协议、
  端点、密钥变量是否已设置、还有几个可选、来源（配置文件或环境变量）。
- **`/status` 增加压缩策略一行**（触发 / 保留比例），仅在启用压缩时显示。
- **ACP 模式也接受配置文件**，与 REPL 同一解析路径——两个入口的 provider
  来源必须一致，否则会出现「REPL 能连、ACP 连不上」这类只在协议形态上
  暴露的怪事。

### Breaking

- **`DOUGONG_PROVIDER_*` 环境变量不再是唯一入口**，但仍是最高优先级；
  只设环境变量的现有用法**行为不变**。此条列出是因为文档与报错文案都变了：
  缺配置时的提示从「请设置三个环境变量」改为「写配置文件，或设环境变量」。
- **`Dougong.Ai` 新增依赖 `Tomlyn 2.10.1`**（内核仍零第三方依赖）。
  不手写解析器的理由：转义、多行字符串、数组、内联表都容易写出解析偏差，
  而偏差表现为「读到的值和文件里写的不一样」，排查成本远高于一个依赖。

- **`ContextLimits` 增加三参数构造函数，构造时即校验**。
  `new ContextLimits(4_000, 4_096)` 现在会在构造处抛
  `ArgumentOutOfRangeException`，而不是等第一次对话。
  - 带 `[SetsRequiredMembers]`：它让编译器**不再检查调用方**是否设置了
    required 成员。将来加第五个 required 成员却忘了在构造函数里赋值，
    编译器不会报错。这个代价已写进注释。
  - `with` 表达式与无参构造（对象初始化器写法）均不受影响，已实测。

- **`LoopAgentRuntime` 在装配时校验预算**（`limits?.Validate()`）。
  对象初始化器写法绕过了构造校验，这条路必须在连接运行时补上，
  否则配置错误仍会拖到第一轮对话才爆——那正是要修的场景。

### 为什么不改「不传 = 不压缩」的默认值

`LoopAgentRuntime` 的 `limits`/`compactor`/`summarize` 默认都是 `null`，
`null` 就是关闭压缩。曾考虑把默认改成「自动压缩」，但：

1. 这个语义**被测试钉住**——`CompactionWiringChecks.cs` 明确断言
   「未配置预算时必须保持旧行为：完整历史送入模型（向后兼容契约）」
2. SDK **猜不出模型窗口**。没有窗口就算不出阈值，猜一个必然错一半，
   而错的两个方向代价不对称（填小过早压缩，填大永不触发）

所以本版只硬化「配置不合法要早炸」，不动「没配置就不启用」。

### 为什么现在才让配置文件存在

此前 README 与 `getting-started.md` 都写着「任何文件都不会保存密钥」，
而实际实现是「**没有任何配置文件**」。这两条被绑在一起了，但它们是两件事：

- **密钥不能落盘** —— 这条不可让渡，且现在仍然成立
- **端点、模型、协议不能落盘** —— 这条从来没有理由

把端点信息也逼进环境变量，代价是多 provider 根本无从表达：
`FromEnvironment()` 只能返回一个配置。Codex 的 `env_key`、dsh 的
`CredentialRef`、Hermes 的 `key_env` 三家用的是同一个解法——
**配置里放变量名，值仍从环境取**。我们照做，于是那个"刻意"的理由
（配置文件会进 git、进备份、进日志）不再成立：进 git 的只有变量名。

这条边界的判据也顺带写进了 `goal.md` §3：端点地址表不是 provider 矩阵。

## [0.1.2-alpha.2] — 2026-10-30

**只改文档，无代码变更。**

### Changed

- `architecture.md` §2.3 加一条指向：将来若要公开宿主协议，抽的是
  「会话协议包」而不是「分帧包」。桌面端已有的 `DougongDesktop.Ipc`
  比 `Pi.Protocol` 更贴业务（有会话/条目/审批这些概念，不止是字节怎么切），
  其成熟度评估与抽包触发条件记在 Desktop 仓库的
  `docs/ipc-protocol-readiness.md`。

## [0.1.2-alpha.1] — 2026-10-30

> ⚠️ **本版含破坏性 API 变更**（见下方 Breaking）。

### Added

- **`UsageFailureKind.ContextOverflow`：溢出终于有独立分类**。
  上一版加了溢出恢复，但账目里没有对应类别——溢出的 400 落到状态码兜底
  分支的 `Unknown`，宿主看不出"这个错误值得重试"，只会当成永久失败。
  而它恰恰是唯一能靠压缩自动恢复的一类。
  - **判定必须排在状态码之前**：超限与参数不合法都返回 400，状态码分不开。
    若让状态码先判，溢出永远到不了文案匹配那一步，前面的识别和恢复全部白做
  - 判据双保险：专用异常类型 + 异常链上的响应体文案
    （第三方连接器只给 `HttpRequestException` 时靠文案认出）
  - 普通 400（参数错误）仍归 `Unknown`，不能因为放宽匹配把参数错误当成溢出
    ——那会白压一次历史，有损且不可撤销

- **上下文溢出恢复**。此前 provider 判定"上下文太长"时抛一个通用
  `HttpRequestException`，整轮失败——而这是最该自动恢复的一类失败。

  **识别**（`ContextOverflowDetector`，三层判据）：
  - 错误文案：覆盖 Anthropic / OpenAI / Bedrock / Groq / llama.cpp /
    MiniMax / Kimi / Mistral / Ollama / 通义 / 中文厂商等，
    来源是 pi.net 的 `Overflow.cs` 实际文案表，不是猜的
  - **裸措辞一律不匹配**（照 dsh 的原则）：`too many tokens`、
    `token limit exceeded`、`exceeds the limit of N` 这类宾语不明的写法
    被删掉或收紧为"必须提到 context"。dsh 的注释原话：
    *"'Exceeds' wording is safe only when its object is explicitly the model context."*
    代价是可能漏判某些简写报错；收益是**不会被无关错误触发压缩**——
    压缩有损且不可撤销。
  - **排除清单**：Bedrock 的 `ThrottlingException` 含 "too many tokens"，
    会被正向模式命中——不排除就会因一次限流**白压一次历史**（有损且不可撤销）
  - **静默溢出**：调用"成功"但 `usage.input` 已超过配置窗口，
    说明我们对窗口的认知是错的；不处理则下一轮必然失败
  - **截断溢出**：`stop_reason=length` + 输出 0 + 输入 ≥99% 窗口
    （小米 MiMo 一类）。判据里的 99% 是必要的，否则"模型主动不回答"
    也会被当成溢出

  **恢复**（`LoopAgentRuntime`）：
  - 强制压缩一次（`Plan(force: true)`）→ 验证历史**真的变小** → 重发同一请求
  - **必须验证有缩减**才重试：压完一样大就重发，只会得到同一个错误
  - **只试一次**：再溢出就失败，不无限循环
  - 耗尽时报**原始 provider 错误**，不报"压缩失败"——
    压缩是我们尝试的手段，超限才是原因

### Changed

- **尾部保留量改为「条数下限」与「窗口比例」的双重约束**，
  不再固定 6 条。原因是固定条数在两种极端下都不对：
  - 6 条短对话约 300 token——保住了但没意义
  - 6 条含工具输出的消息可能两万 token——保留太多，压完等于没压，
    很快又触发（**这是"长会话反复压缩"的一个可能原因**）
  现在取 `max(6 条, 有效预算 × 0.16)`，并按 dsh 的 `retainRatio` 取值。
  - **必须留至少 1 条可压**：否则比例算出的保留量会吃掉整个历史，
    小窗口用户从"压得太狠"变成"完全压不动"——那是倒退
  - **`retainRatio` 必须小于 `triggerRatio`**，构造时校验。
    否则压缩后仍越过阈值、每次调用都压一次，表现是会话越来越慢、
    账单越来越高，且没有任何错误提示

- `embedding-guide.md` 的示例窗口从 128K 改为 1M，并注明「填你所用模型的
  实际窗口，不要照抄」。原数字是写文档时随手填的，不是实测值。

> ⚠️ **本版含破坏性 API 变更**（`IContextCompactor.Plan` 增加参数）。
> 完善阶段尚未有外部使用者，直接改而不走弃用窗口
> （见 [compat-policy.md](docs/compat-policy.md) §6.1）。

### Breaking

- **`UsageFailureKind` 插入 `ContextOverflow`，后续成员的值顺移**。
  这是刻意的：该枚举只用于内存比较与指标标签（标签走 `ToString()`
  而非数字），不落盘、不跨进程，因此调整顺序没有兼容风险。
  若将来要序列化它，必须先固定所有值再发布。

- **`SlidingWindowCompactor` 构造函数增加 `retainRatio` 参数**（默认 0.16）。
  记录类的主构造签名因此改变，已编译的调用方需要重新编译。
  只传 `(preservedHead, preservedTail, triggerRatio)` 的源码级调用仍可编译。

- **`IContextCompactor.Plan` 增加 `bool force = false` 参数**。
  接口加参数会让**现有实现全部编译失败**（这是 ApiCompat 的 CP0006 抓到的）。
  自定义压缩器需要补这个参数；不需要强制压缩时忽略即可。
  - 为什么必须加：provider 判定溢出时，说明**窗口配置不可信**
    （填大了或实际上限更小）。沿用那个窗口算触发阈值会得出"不需要压"，
    恢复逻辑就永远压不了东西——实测踩到过：窗口配 200 万、历史 2 万，
    provider 报溢出，`Plan` 返回 null，恢复空转。

### Fixed

- `HttpClientChatClient` 的流式路径现在把 `StopReason` 带出来
  （`ChatStreamDecoder.StopReason`），供截断溢出判定使用。

- **流式调用中途停止时账目漏记**。成功记录原先写在 `while` 循环之后，
  而调用方 `break` 会让枚举器直接 Dispose、循环退出——那一行永远不执行，
  这次调用在账目里**完全消失**。漏记比记错更隐蔽：总数只是偏低，
  没有任何异常迹象。改用 `finally` + `recorded` 标志覆盖全部退出路径
  （正常结束、提前 break、抛异常），且不重复记账。

- 复检确认的另一处：**非托管 dll 不会中断整批扫描**（`BadImageFormatException`
  被归成 `Failed`，符合"读不出来"而非"不是插件"的语义）。没有缺陷，
  补了测试钉住。

## [0.1.1-alpha.3] — 2026-10-29

> **注**：本版的包内容包含两个在"release 提交"之后才完成的修复
> （`InvalidResponse` 接线、畸形响应报错）——包是从最终代码打的，
> 而 CHANGELOG 写成时那两个修复还没进。已核验：已发布的 alpha.3 里
> 确实有 `InvalidWireResponseException`。下不为例：发版提交应当就是
> 最终代码状态。

> ⚠️ **本版含破坏性 API 变更**（相对 `0.1.1-alpha.2`）。
> 完善阶段尚未有外部使用者，改动成本为零，因此直接改而不走弃用窗口
> （见 [compat-policy.md](docs/compat-policy.md) §6.1）。
> **基于旧版编译过的程序集需要重新编译**，源码级调用不用改。

### Breaking

- **`UsageRecord` 新增 `FailureKind` 参数**（末尾可选）。
  同样是"record 加参数 = 构造签名变化"，已编译的调用方需要重新编译。

- **`PluginManifest` 的手写构造函数新增 `display` 参数**（末尾可选）。
  这里要更正一个容易想错的地方：**手写构造函数 + 可选参数 ≠ 二进制兼容**。
  `PluginManifest` 虽是手写构造，但它是 record，构造签名变了之后
  已编译的调用方同样会 `MissingMethodException`。ApiCompat 报 `CP0002`。
  源码级调用不用改，重新编译即可。
  （`PluginSummary` 改用 `init` 属性，就是为了避开这个问题。）

### Added

- **`PluginLoadStatus.AlreadyLoaded`：已存在的插件不再混进 `Failed`**。
  重复加载同一插件时，原来只在 `Reason` 里写"插件 'x' 已登记"，
  UI 要靠字符串匹配才能区分——SDK 改一下措辞就失效。
  - 两种情况的用户动作相反：已存在不用做任何事（也许只是想刷新列表），
    真失败要用户排查。混在一个状态里只能靠猜。
  - 这与 `Ambiguous` 是同一条思路：状态按"用户该做什么"分，
    不按"内部发生了什么"分。
  - `AlreadyLoaded` 带上 `PluginId`，UI 用它关联列表里已有的那一行；
    `IsUserVisible` 返回 false。
  - **新增公开异常 `PluginAlreadyRegisteredException`**：判断依据是异常类型
    而不是消息文本，消息改了也不会静默失效。

- **LLM 调用失败现在有分类**：`UsageRecord.FailureKind`（`UsageFailureKind` 枚举）。
  此前只有 `Succeeded: true/false`，"今天失败率 30%"无法回答是 key 过期、
  还是 provider 挂了、还是我们代码出错——三种处理方式完全不同。
  - 类别：`Unauthorized`（401/403）、`QuotaExceeded`（402）、`RateLimited`（429）、
    `NotFound`（404）、`ServerError`（5xx）、`NetworkError`、`Timeout`、
    `Cancelled`、`InvalidResponse`、`Unknown`
  - **`Cancelled` 与 `Timeout` 必须分开**：两者都是 `OperationCanceledException`，
    区别只在"调用方令牌有没有触发"。混在一起会让用户按 Ctrl+C 污染故障率。
    `UsageFailureClassifier.CountsAsFault` 明确排除 `Cancelled`。
  - **判不出来的归 `Unknown`，不挑一个最像的凑数**：错的分类比没有分类更糟，
    会把排查引向错误方向。
  - `failure_kind` 作为低基数标签进入指标（11 个值）；
    具体错误消息是高基数的，绝不进标签。
  - **范围只含 LLM 调用**：工具审批拒绝、schema 校验失败发生在调用模型之外，
    不计 token，由 `ToolDispatchResult.Outcome` 表达。

- **`HttpClientChatClient` 把 HTTP 状态码放进 `HttpRequestException.StatusCode`**。
  此前只写进消息文本，要靠正则解析才能取到——上游改措辞就会静默退化成
  `Unknown`。这是修一个已有缺陷：结构化数据本来该有，只是没设。

- **`LoadFromDirectoryAsync`：目录级批量加载**。一次扫描目录下的
  `*.dll` 并逐个加载其中的插件，返回每个程序集一条 `PluginLoadResult`。
  真实插件包通常是 `Plugin.dll` + `Helpers.dll` + `Contracts.dll`，
  而 `LoadAsync` 一次只处理一个 dll、一个 `IPlugin` 类型，宿主无从知道
  "这个目录里有哪些插件要装"。
  - 只扫 `*.dll`，**不递归子目录**（子目录是依赖区）
  - 无 `IPlugin` 实现的 → `Skipped`（依赖库，不是失败）
  - 一个 dll 内有多个实现 → `Ambiguous` 并列出候选，**不擅自挑一个**
  - 单个失败不抛异常，整批结果照常返回——"9 成功 1 失败"要如实报成 9+1
  - **不做 NuGet 下载**：那是分发策略不是内核能力，塞进 SDK 会引入
    HTTP + 包解析依赖以及版本冲突、私有源、认证一整套问题

- **`PluginDisplayInfo`：插件的展示元信息**（`Title` / `Description` / `Author`，
  全部可选）。载体是 `PluginManifest` 而非目录旁的元数据文件——两个数据源
  会不一致，manifest 来自插件本身才是唯一权威。
  - 图标刻意不进 manifest：那是 UI 资源，SDK 一旦支持路径引用就要定义
    目录布局、体积上限、越界与符号链接校验，属于宿主的产品策略
  - 不做多语言：本项目还没有外部插件作者，先冻结语言协商与回退链
    正是 host-layering-decision §4.4 反对的"预先冻结格式"

- **`PluginSummary.Display`**（`init` 属性）。列表页因此能显示标题而不是只显示
  `sess-xxx` 风格的 Id。只带字符串值、不带 `PluginManifest`——
  manifest 里的 `ServiceRequirement.Type` 对动态插件而言是插件 ALC 的类型，
  长期保留会阻止程序集回收。

## [0.1.1-alpha.2] — 2026-10-29

> **这是 nuget.org 上的已发布版本，内容冻结。**
> 之后的改动进入 `0.1.1-alpha.3`——版本号不能重用，已发布的内容不可修改。

### Breaking

- **`PluginStateChange` 与 `ToolDispatchResult` 的构造函数新增参数**：
  - `PluginStateChange(..., PluginDiagnostic? Diagnostic = null, TimeSpan? Elapsed = null)`
  - `ToolDispatchResult(..., ToolPermission? Permission = null,
    TimeSpan? ApprovalElapsed = null, TimeSpan? ExecutionElapsed = null)`
  **源码级调用不用改**（新参数有默认值），但**已编译的程序集会 `MissingMethodException`**
  ——record 加参数会替换原构造函数与 `Deconstruct` 签名。
  这是 ApiCompat 报 `CP0002` 抓到的，不是我预判到的：我原以为"可选参数=兼容"。
  重新编译即可，无需改代码。

### Added

- **工具派发耗时分成两段**：`ToolDispatchResult.ApprovalElapsed`（等审批）与
  `ExecutionElapsed`（工具执行）。合成一个总耗时无法归因——前者取决于人多快确认，
  后者取决于工具本身多慢，优化方向相反。
  各段在"没有发生"时为 `null` 而不是 `0`：没配审批器与"审批瞬间通过"是两件事，
  用 0 冒充会让统计里混进假的"审批很快"。

- **插件激活耗时**：`PluginStateChange.Elapsed`，只填在 `Activating → Active` 上，
  其余迁移为 `null`。挂在状态迁移上而不是单独发事件，因为耗时天然属于某一次迁移；
  拆成两条消息会要求订阅方自己配对，并发下容易配错且没有迹象。

- CLI 工具行显示两段耗时（`审批 1.2s / 执行 45ms`）。毫秒级单独格式化，
  不复用秒级的 `FormatDuration`——那会把 45ms 显示成 `0s`。

### Fixed

- **畸形响应不再静默记成成功**。HTTP 200 之后如果响应体解析不出任何内容，
  `HttpClientChatClient` 原先静默结束、产出零个 update，账目记成成功——
  用户看到"成功但没有任何内容"，无从判断是模型没说话还是协议出了问题。
  这也让 `UsageFailureKind.InvalidResponse` 成了一个**死枚举**：
  枚举里有位置，但没有路径能触发它。
  - 现在分两种情况报错：一条 SSE 负载都没看到（网关错误页、代理改写、
    端点指向非流式接口）→ 抛 `InvalidWireResponseException`；
    看到了负载但解析不出内容（协议实现与 provider 输出不符）→ 同样抛
  - **有终结信号时允许零内容**：模型确实可以什么都不说，那不是缺陷
  - 新增公开异常 `InvalidWireResponseException`（继承 `InvalidOperationException`）：
    用类型而不是消息文本判断，消息改了也不会静默失效

- **`scripts/update-api-baseline.sh` 一直在复制最老的包**。它用
  `ls *.nupkg | head -1` 选文件，拿到的是字典序第一个（`0.1.0-alpha.1`），
  于是"更新基线"每次都在复制旧包，基线永远停在最早版本——
  ApiCompat 一直在拿最老的包比对，真实变更淹没在累积的旧差异里。
  改成从 `Directory.Build.props` 读当前版本，找不到就报错退出。
  实测：修复前六个基线包版本都是 `0.1.0-alpha.1`，修复后同步到当前版本。

## [0.1.1-alpha.1] — 2026-10-29

> **版本号为什么从 `0.1.0-alpha.2` 跳到 `0.1.1-alpha.1`**：本版包含**新增公开 API**
> （`AgentEvent.ReasoningDelta`、`AgentPhase`、`AgentPhaseTracker`）。
> 按 [compat-policy.md](docs/compat-policy.md) 的规则，新增功能属 minor 变更，
> 不留在 `0.1.0` 的 alpha 序列里。

### Fixed

- **CLI 终端渲染两处真机缺陷**（`0.1.0-alpha.2` 存在，需升级修复）：
  - **`ESC[s`/`ESC[u` 存不住光标位置**。底部活动区靠"保存光标 → 往下画 →
    恢复光标"避免覆盖正文，而这两个序列是 SCO 的私有扩展，真实终端与
    pyte 都不保证生效。用 pyte 实测：`ESC[s … ESC[u` 之后光标停在错误位置，
    `ESC 7 … ESC 8`（DECSC/DECRC）才正确。光标没回去就是屏幕上两行字叠在一起。
  - **补白写满最后一列触发自动折行**。活动行被补白到正好等于终端宽度，
    写满最右列时终端自动换行、光标跳到下一行，之后所有定位偏移——
    表现为活动行只剩一个 spinner、文字跑到别处。现在宽度上限改为 `width - 1`。
  - 另修 `Clear()` 只擦屏幕不清内容（导致陈旧状态栏在回合结束后被重画）、
    `stderr` 绕过底部区域保护（`[结束：Failed]` 直接打在活动行上）。

### Added

- **新增 `AgentEvent.ReasoningDelta`：推理内容现在有实时事件**。
  此前 `LoopAgentRuntime` 只把 `AgentPropertyKeys.Reasoning` 追加进历史，
  **从不构造事件**——宿主拿不到实时推理流，UI 只能在会话恢复时补显示。
  这是一处如实记录过的能力缺口，且**插件补不了**：插件只能订阅已是
  `AgentEvent` 的东西，而这份数据在运行时就已被吞掉。
  - 与 `TextDelta` 分离：推理不是回答，且常带未定稿的自我纠错
  - 两条通道并存：事件给 UI，历史保证会话恢复后推理仍完整
  - 是否出现取决于 provider；有对偶检查钉住"没有推理时不得产出空事件"
  - ACP 侧投递为 `agent_thought_chunk`（协议标准消息类型，此前一直是空的）
  - CLI 默认不显示（Plain 档须逐字一致），`DOUGONG_SHOW_REASONING=1` 打开

- **新增公开类型 `AgentPhase` 与 `AgentPhaseTracker`（Agent 层）**。
  阶段推导从 CLI 提升为 SDK 契约：自己做宿主的用户不该各写一套。
  - `AgentPhase` 七个值，其中 `Reasoning` 与 `Thinking` 分开——
    "什么都还没来"与"模型确实在动"，长时间无输出时感受完全不同
  - `AgentPhaseTracker` 提供事件 + 计时的状态推导（含去抖与失败停留），
    纯逻辑、无 UI 依赖、不加锁（并发策略交给调用方）
  - **不调 `Tick` 的后果不是"不刷新"，而是阶段永远停在最后一个事件上**
  - CLI 的 `ActivityPhase` 改为它的别名，`ActivityState` 内部委托，
    不再保留第二份实现

## [0.1.0-alpha.2] — 2026-10-29

### Added

- **品牌标志全面替换为"合构"黑白质感版**。旧方案（阶梯环：玄黑底 + 米白线）
  已整体归档到 `docs/brand-archive/stepped-ring/`。
  新素材包含主标志（纯黑/纯白）、横纵组合稿（字标已转路径，不依赖机器字体）、
  九个尺寸的应用图标与多帧 ICO。**质感只用于应用图标**，主标志仍是纯黑白。
  README 顶部图同步替换。
  新增 `-- brand` 自检套件 6 条：尺寸齐全、正方形且带 alpha、ICO 帧与文档一致、
  主标志文件存在、README 提到的路径真实存在、`assets/logo.png` 与当前图标逐字节相同。
  最后一条防的正是"换了素材但 README 顶部还是旧图"——那是最容易漏的一处。

- **新包 `Dougong.Hosting`**：把内核接线从 `Dougong.Cli` 抽出来，
  CLI 与 Desktop 共用。包含 `KernelAgentHost`（注册 4 个插件进内核、
  按依赖激活、异常时清理、把服务引用适配成接口、订阅失败诊断）与
  `KernelAgentRuntime`（把 `IAgentRuntime` 包成内核服务，租约粒度为一回合）。
  **它不是产品层**：不含工具集、提示词、`DOUGONG_*` 解析。
  抽出的理由是这段代码抄错会**静默出错**（注册顺序、accessor vs 裸实例、
  异常清理），而不是分层更好看——理由与边界见
  [host-layering-decision.md](docs/host-layering-decision.md) §4.5。
  ApiCompat 已覆盖（基线 `artifacts/baseline/Dougong.Hosting.nupkg`）。

- **底部活动行与状态栏**（CLI，真终端下）：等待模型响应时显示当前阶段、
  已耗时、模型名、上下文占用率与本轮耗时。**没有任何"等待模型"的 AgentEvent**，
  所以它由事件加计时混合驱动——指令发出瞬间亮起，不用等第一个字。
  - 输出被重定向时**完全不启用**（实测 `Console.SetCursorPosition` 抛
    `IOException`，且写控制序列会污染全部自检套件的断言）
  - 正文流式输出期间整块收起，不与正文抢光标
  - `DOUGONG_TUI=0` 可关闭
  - 不做全屏（`AlternateScreen`）：历史仍归终端自己的 scrollback 管理

- **`/status` 命令**：显示本次会话的完整配置——会话路径、工作区、shell 开关、
  压缩阈值、L1 记忆、MCP server 列表、终端档位、底部活动区是否生效。
  首页为保持简洁折叠掉的信息都在这里。所有值**读实际状态**而不是重算环境变量。

- **终端宽度按显示宽度计算**：中文在等宽终端占两格，此前按 `String.Length`
  算会让补白溢出，整行折行后重绘时上一帧擦不干净（状态栏越用越乱）。
  现在 CJK 与全角符号按 2 格计，活动行与状态栏在所有宽度下都不超出终端。

### Fixed

- **CLI 输出改为固定 UTF-8，不再跟随控制台代码页**。中文 Windows 默认代码页是
  936（GBK），此前 `--help`、`/status` 等输出里的汉字全是 GBK 字节：
  直接调用 `.exe` 时，任何按 UTF-8 读取的调用方（CI、脚本、父进程日志）
  拿到的都是乱码；而经 `dotnet run` 启动却正常，因为后者会设控制台编码。
  这种"换启动方式就变"的行为最难排查，现固定在 `Main` 开头设置，
  且验证过不影响 Plain 档的零 ANSI 序列保证。

- **未知命令行参数不再被静默忽略**。此前 `dougong --docter`（拼错 `--doctor`）
  会忽略该参数并**直接进入交互对话**，同时创建会话文件——用户以为在跑自检，
  实际开了个会话。现在报 `未知参数：--docter` 并退出 2，且这条检查排在
  provider 配置检查之前（缺配置 + 参数拼错时报的是参数错，那才是根因）。
  带值形式 `--resume x` 与 `--resume=x` 均不会被误判。

### Changed

- `Dougong.Cli` 不再自己定义 `KernelAgentHost` / `KernelAgentRuntime`，
  改为引用 `Dougong.Hosting`。**CLI 的命令行行为与开关完全不变。**
- 架构分层表新增一层：`Kernel(0) ← Agent(1) ← Hosting(2) ← {Ai,Mcp,Acp}(3) ← Cli(4)`。
  `Dougong.Hosting` **不得**引用 Ai/Mcp/Acp——同层互引被架构测试禁止。

- `Dougong.Cli`：`--help`（`-h`）。**排在 provider 配置检查之前**——
  刚装完工具的人第一件事就是敲它，那时还没配 provider 密钥；
  若先报"缺少 provider 配置"，用户连有哪些命令都不知道。
  帮助里列出全部命令、三个必需环境变量、可选开关与对话内命令。
- `dotnet tool` 安装链路：包 `Dougong.Cli`（命令名 `dougong`）已实测可装可卸，
  自带全部依赖（6 个 Dougong 程序集 + 12 个第三方），
  装完能在**项目目录之外**运行。
- `spike` 的 `-- load-plugin <dll>`：加载任意插件程序集并报告结果，
  弥补指南 §6 的断点——读者能编译出 dll，却没有办法确认内核认不认它。
  走的是生产路径 `DougongKernel.LoadAsync`，不是另写一套验证逻辑；
  会验证卸载（只会加载不会卸载的插件会泄漏），失败时列出最常见的三类配置错误。
- `Dougong.Cli`：`--report` 可复现信息包。输出产品版本与 commit（取自程序集
  `InformationalVersion`，非硬编码）、平台、provider 配置形态、最近会话的**元信息**
  （文件名/大小/记录数，不读内容）、其它开关状态。
  **硬约束：绝不含密钥与用户内容**——这份文本的用途就是被贴到 issue，
  一旦带密钥就撤不回来。密钥只报"是否设置 / 长度 / 是否含首尾空白"。
  同样排在 provider 配置检查之前，缺配置时也能生成。
- `Dougong.Cli`：`--doctor` 启动自检。逐项检查运行时、provider 配置（含连通性）、
  工作区可写、会话目录可写、L1 记忆开关，每项失败都给出**下一步做什么**；
  退出码 0 = 可启动，1 = 有失败项。**它排在 provider 配置检查之前**——
  否则缺配置时会先退出，自检永远跑不到，而那正是最需要它的时候。
  密钥只报告"已设置(长度)"，绝不打印值。
- `Dougong.Cli`：`DOUGONG_LOG` 分级日志（`error`/`warn`/`info`/`debug`）。
  **未设置时行为与加它之前完全一致**；`info` 输出启动事实（会话、工作区、
  存储等级、内核接线、压缩、MCP 数量），`debug` 额外输出每轮细节。
  一律写 stderr（ACP 模式下 stdout 归协议所有）；不打印密钥与用户输入原文。
  无法识别的值会明确警告而非静默忽略。
- `docs/troubleshooting.md`：故障排查对照表，每一条都来自实际遇到的问题，
  并注明"这是缺陷还是环境问题"。
- `Dougong.Agent`：`ToolResultLimits` 与 `AgentEvent.ToolResultTruncated`。
  工具结果进入**模型上下文**时按 32K 字符上限裁剪（保留头 24K + 尾 6K，中间带显式标记）。
  **会话日志与会话恢复仍使用完整原文**——裁剪是上下文卫生，不是数据丢失。
  此前一次 `read_file` 读大文件或 MCP 返回大 JSON 就能挤爆窗口，是长任务崩溃的直接原因。
  **行为变化**：模型现在看到的是裁剪后的内容，超限时会收到 `ToolResultTruncated` 事件。
- `Dougong.Agent`：`SlidingWindowCompactor` 不再把最近一次 `todo_write` 计划压进摘要区间。
  计划被摘要掉后模型失去"我在做什么"的显式记录，是长任务目标漂移的典型机制。
  只改压缩器，不改模型输入结构，也不碰 `IMemoryInjector` 的语义。
- `Dougong.Agent`：L1 偏好记忆层（`MemoryArtifact`、`MemoryStore`、`StoreMemoryInjector`、
  `MemoryPrompt`、`MemoryDiagnostics`）。产物与启用严格分离，白名单硬编码
  （`PreferenceKeys`：`language` / `output.format` / `naming.convention`），
  审批绑定内容 SHA-256，跨工作区默认不传播。
  **这是 `design.md:236` 列出但此前从未实现的切片**，也是 M2 唯一的范围欠账。
  验证范围要说清：验收 2–6（安全性质）已实现并逐项反证；
  **验收 1（记忆是否改善任务表现）需要真实模型 + 独立评测集 + 预先记录的指标，
  本切片不做**——所以只能说"管道安全且可撤销"，不能说"记忆有效"。
- `Dougong.Agent`：`LoopAgentRuntime.Memory` / `MemoryWorkspace`（`init` 属性）
  与 `IMemoryInjector`。为 null 即关闭该数据流，不产生任何偏好注入。
  用 `init` 属性而非构造参数，避免破坏已有构造函数签名。
- `Dougong.Agent`：`MemoryStore.PutAsync` 拒绝版本倒退。
  允许倒退等于允许"用旧快照覆盖撤销"，而旧快照最常见的来源是中断后重放。
- `Dougong.Agent`：`MemoryStore.ReadArtifactsAsync` 改为"最后写入胜"而非"最高版本胜"。
  按版本选胜会让版本号未递增的撤销被**静默忽略**，而调用方以为成功。
- `Dougong.Cli`：`/memory` 命令，列出**全部**产物（含未生效）并说明每条不生效的原因。
  原因文本与注入器共用 `MemoryDiagnostics`，避免展示与实际注入漂移。
- `Dougong.Cli`：`DOUGONG_MEMORY` 开关（默认关闭）。启用即意味着偏好内容进入
  后续每次 prompt、可能发给远端模型——按 `skills-evolution.md §4` 必须显式开启。
- 验收 1（记忆效果对照）的测量装置与实测结果：`spike` 的 `-- l1-effect`
  （10 个留出任务、有/无记忆两组、机械化判据、预先登记的最小提升 50%）
  与 `-- l1-harness`（装置自检 6 项，不需要真实模型）。
  缺凭证时 `-- l1-effect` 明确报"未运行"并返回非零，绝不算通过。
  **实测：6 家 provider × 2 种协议共 14 个组合，提升 60%–90%（中位数 80%），
  14/14 超过 50% 阈值。** 适用范围仅限被测模型与这 10 个任务。
  实验记录属于内部材料，不在本仓库。
- `Dougong.Agent`：`ToolDescriptor.MayHaveIrreversibleEffects`（默认 false）
  与 `UnknownOutcome.MayHaveIrreversibleEffects`（默认 true）+ `RecoveredSession.Retryable`。
  恢复时据此区分「只读工具崩溃，可安全重试」与「可能已产生副作用，必须人工核实」。
  **此前所有未知结果一律拒绝恢复**——一次只读工具崩溃会让整个会话报废。
  用 `init` 属性而非构造参数，避免破坏已有调用的构造函数签名（ApiCompat 在 CI 上
  精确报出了这一点，随后按 CP0002 修正）。
- `Dougong.Kernel`：`PluginDiagnostic` 增加 `Stage` 与 `Hint`，
  用于把失败定位到阶段并给出下一步建议（M3 切片 3.4）
- `Dougong.Agent`：`TodoWriteTool` 与 `PlanTool`，模型可显式维护计划；
  运行时投影为 `AgentEvent.PlanUpdated`（M2）
- `Dougong.Agent`：`AgentPropertyKeys.Reasoning` 中性键；`Dougong.Ai.WireCompat`
  承载协议内方言差异（`ReasoningField` / `MaxTokensField`）
- `Dougong.Agent`：`ToolExecutionPlan.Reads` / `Writes` 资源级读写键
- `Dougong.Agent`：`IStoreAccessor` / `IApproverAccessor` / `IDispatcherAccessor`，
  以及 `Fixed*` 三个显式固定实现
- `Dougong.Agent`：`UnknownOutcome.ArgumentsJson`，未知结果对账时可看到调用参数
- `Dougong.Cli`：启动横幅展示存储的 `Durability` 等级

### Changed

- `Dougong.Agent`：`ToolDispatcher` 与 `LoopAgentRuntime` 不再接受裸 `IAgentStore` /
  `IToolApprover` / `IToolDispatcher` 长期持有——前者保留以兼容旧调用点（内部包装为
  `Fixed*`），新代码应使用 `*Accessor` 重载
- `Dougong.Agent`：`ToolResourceGate` 的锁表改为进程级共享（跨会话互斥此前不成立）

### Fixed

- 跨会话工作区互斥失效：锁表是实例字段，同一工作区的两个会话各持一把锁
- 生成 `ToolCallStarted` 记录时未写入调用参数，导致恢复时无法对账

---

## [0.1.0-alpha.1] — 2026-10-24

首个可运行版本。M0（内核）、M1（执行契约）、M2（协议与集成）。

### Added

- `Dougong.Kernel`：插件生命周期（7 状态）、服务注册表、代次绑定调用租约、
  事件总线、collectible ALC 动态装卸、共享契约登记。零第三方依赖。
- `Dougong.Agent`：`LoopAgentRuntime`（自研循环）、`ToolDispatcher`（唯一执行入口，
  schema 校验 + 审批 + 资源锁 + 执行前复核）、`JsonlAgentStore`（提交屏障 + 单写者租约）、
  会话恢复与分支、上下文压缩、5 个内置工具
- `Dougong.Ai`：三种线协议（OpenAI chat-completions / responses / Anthropic messages），
  用量账本与 BCL `Meter` 指标
- `Dougong.Mcp`：工具桥接、list_changed 热更新、resources/prompts、stdio 与 HTTP 传输
- `Dougong.Acp`：Agent 端 stdio 宿主、会话方法全set、`request_permission`、
  `elicitation/create`（`ask_user`）
- `Dougong.Cli`：REPL 与 `--acp` 两个入口，共用同一装配

### Known limits

- 不做插件热更新：替换插件需重启宿主（.NET ALC 是协作式卸载，热重载成本远高于 JS）
- 存储只声明 `SurvivesProcessCrash`，不声明断电安全（需要掉电测试条件）
- 工具幂等键未实现（需要远端工具配合）

---

## 维护方式

基线包放在 `artifacts/baseline/`，与 `artifacts/packages/` 分开：

| 目录 | 用途 |
|---|---|
| `artifacts/baseline/` | ApiCompat 比对的基准，**只在发版时更新** |
| `artifacts/packages/` | 当前构建产物，每次 pack 覆盖 |

更新基线的方法（发版时执行）：

```bash
# 1. 从当前 HEAD 打包
dotnet pack src/Dougong.Kernel src/Dougong.Agent -c Release

# 2. 复制为基线
cp src/Dougong.Kernel/bin/Release/Dougong.Kernel.*.nupkg artifacts/baseline/Dougong.Kernel.nupkg
cp src/Dougong.Agent/bin/Release/Dougong.Agent.*.nupkg artifacts/baseline/Dougong.Agent.nupkg
```

**为什么基线要单独放**：如果直接比对 `artifacts/packages/`，那么"上一次 pack 的产物"
会成为基线，任何改动都不会被检出——基线会自己跟着代码走，等于没有基线。
