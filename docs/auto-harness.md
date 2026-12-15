# 回到 openJiuwen Auto Harness 的设计目标

最初参考 openJiuwen 的 Auto Harness，目标是提供宿主可选的评测驱动进化层：收集反馈与执行证据、识别问题、建立任务、生成候选、隔离评测、比较效果与成本，再按宿主策略激活或保留旧版。应用侧优先；SDK基座改进产出代码变更供测试和审阅。Darwin后来只用于补充Skill行为评测方法，不能替代整个目标。

## SDK 应用层闭环

2026-12-14 已在 `Dougong.Evolution` 主线接通真实应用策略优化。见[真实验收与复核](../samples/auto-harness-live/README.md)。

1. [HarnessTraceDiagnosis 和 AutonomousHarnessPlanner](../src/Dougong.Evolution/HarnessAutonomy.cs) 将真实开发轨迹、失败检查和成功保护案例交给规划模型。按信号和工具聚合，检查失败证据引用、生成用量、可用工具和结果导出许可。
2. [RunWorkflowAsync](../src/Dougong.Evolution/HarnessWorkflow.cs) 将策略绑定到实际模型请求、工具声明和派发、工具完成和最终输出。原生回答、机器输出、宿主评分分开记录。直接导出仅用于宿主逐次授权的无损输出。
3. [AutoHarness.OptimizeAsync](../src/Dougong.Evolution/AutoHarness.cs) 复用现有配对引擎和一次性保留验证，先产出并回读本地包，成功后按配置晋级。新会话绑定完整版本，已有会话保持原版。

自动化边界是宿主提供的任务、独立评测器和策略权限。可执行二进制扩展与 SDK 代码补丁仍使用各自的审阅流程。本次验证的是应用策略编排。2026-12-15 起支持跨业务冻结配对、宿主评分驱动的持续监控与回滚，以及固定提交上的 SDK 补丁验证与 GitHub 草稿交付。详见[运行说明](../samples/auto-harness-live/README.md)。

## 早期接入核查

| 原始目标 | 当前实际实现 | 尚缺 |
|---|---|---|
| 反馈与执行证据 | 已有Agent会话日志、IMessageFeedbackStore；本轮接入AutoHarnessIntake | 跨会话问题聚合、领域数据脱敏策略 |
| 区分应用/基座/环境/偏好问题 | 本轮新增有证据引用的宿主诊断、双层路由、未完成/未知结果否决 | 内置领域诊断器；不能从差评类别证明根因 |
| 建立可复现任务 | Skill及整包评测契约、历史任务适配器、SDK仓库验证 | 自动生成并验证领域任务；执行环境仍由宿主提供 |
| 生成应用能力候选 | 已有Skill生成器；已接入整包候选生成、类型化策略校验和实际Agent加载 | 更复杂的领域资产/依赖规则 |
| 隔离评测和比较 | Skill与整包开发/留出评测；整包已加入质量、耗时、token、费用和逐检查回归门槛 | 价格和领域检查准确性、强隔离由宿主负责 |
| 激活/会话绑定/回滚 | Skill与整个应用能力包的不可变版本、原子激活、持久会话绑定和回滚 | 晋级后生产健康监控 |
| SDK基座进化 | 已接入实际补丁生成、固定提交双clone构建/回归验证、待审包输出 | 共性根因自动发现；真实代码评审/采用由宿主负责 |
| 持续运行 | 当前是宿主显式调用；工单持久去重、有限预算 | 调度、跨运行统计和明确的失败恢复流程 |
| 已证明Agent变好 | 机制/集成验证通过；真实Skill两候选未通过 | 独立真实任务上的有效改善证据 |

历史实验代码提供评测设施与失败证据，不等于完整Auto Harness。不存在“通过测试数量多，所以自进化已经有效”的结论。

## 本轮优先补齐的入口

`AutoHarnessIntake` 从实际 `IAgentStore` 和 `IMessageFeedbackStore` 取快照，将差评关联到被评价的ModelResponse及所属完整运行段：

```text
当前负反馈 + 已提交会话记录
  → 校验目标与运行证据
  → 未知工具结果：对账；缺少终态/无效记录：补证
  → 宿主诊断（须引用本段日志序号）
  → Application：应用能力方案
  → Sdk：代码补丁审阅材料
  → Environment / Preference / Investigate：进入相应调查队列
```

不会将评价写回原Agent上下文，不改原会话、反馈、SDK代码或激活指针。反馈是调查线索。默认 `ConservativeHarnessDiagnoser` 仅将服务/成本类别送环境排查、交互类别送偏好调查，其他送一般调查；不会由差评自动选定Skill或SDK优化器。

宿主的诊断器可以从领域证据定位到Application/Sdk，但SDK只能校验证据序号存在，无法证明诊断推理正确。模型诊断、用户备注和方案内容都不是激活授权。完整运行终态也不代表任务正确；实际验收仍是后续独立步骤。

### 宿主接线

```csharp
using Dougong.Evolution;

var intake = new AutoHarnessIntake(privateHostDirectory,
    hostDiagnoser, applicationPlanner: hostApplicationPlanner,
    sdkPlanner: hostSdkPatchPlanner);
var result = await intake.ProcessAsync(liveAgentStore, messageFeedbackStore,
    new AutoHarnessPolicy("my-host-diagnosis-and-planning-v1")
    {
        MaximumFeedbackItems = 16,
        MaximumRecords = 4096,
        Timeout = TimeSpan.FromMinutes(1),
    }, cancellationToken);
```

宿主实现 `IHarnessDiagnoser` 和按需的 `IHarnessChangePlanner`。应用方案资产类型为Skill/SystemPrompt/ContextPolicy/ToolPolicy/CompletionCheck；SDK方案只允许SdkPatch。两条路径不能混装，不能引用其他运行的日志序号；保存前有数量与体积限制。Intake本身负责诊断/方案留痕；后续已由整包引擎和SDK补丁验证器承接，见[执行闭环](auto-harness-lifecycle.md)。

返回 `ReviewReady` 只表示方案材料齐备：应用方案必须经过隔离重放、领域验收与行为/成本回归检查；SdkPatch还须仓库检查与代码审阅。`RequiresEvaluation` / `RequiresCodeReview` 明确标出这些义务。方案的 `Target` 是文本元数据，SDK不向该路径写入任何文件。非Skill方案不会伪装成SKILL.md塞入原版本库。

### 留痕与去重

每个工单按宿主PolicyId、会话ID、反馈版本和运行证据内容计算SHA-256，目录下包含：

```text
<private-root>/<sha256>/
  claim.json       # 原子独占认领，避免多个实例重复规划
  evidence.json    # 反馈与所属已提交运行段
  diagnosis.json  # 诊断与证据引用（若执行过）
  proposal.json   # 惰性的未验收方案（若成功生成）
  result.json     # Routed / Deferred / ReviewReady / Cancelled / Failed
```

同一反馈与证据重开不会重新规划；反馈更新或新证据会生成新工单。PolicyId须随诊断/规划策略变化，不能为了绕过失败随意改名。中断认领保留，返回AlreadyProcessed时必须查看是否存在结果；它不表示上次已成功，SDK不自动重放回调。工单额度只计新认领，下一次调用可越过已认领条目继续处理剩余反馈。

反馈尾部损坏则整次不处理；会话超出记录/字节预算也不部分生成方案。会话必须是从序号1开始的连续已提交记录，片段/分支引用应由宿主先解析为完整记录。证据默认不越过下一条UserInput，不把其他任务串进问题。缺少工具终态，或可能有副作用的工具超时/执行中取消，会先进入对账。

这是当前反馈/日志的快照，两种存储不是联合事务；在之后采用方案前，宿主还应复查反馈版本与适用性。目录含完整运行文本和工具结果，应保存在私有宿主存储；调用云端诊断器前由宿主脱敏。哈希用于内容身份，不是签名或授权。对忽略取消的诊断/规划回调，SDK停止等待，但宿主仍负责终止自己的进程。文件存储失败会抛出，认领保留，不以成功结果掩盖。

## 验证

```bash
dotnet run --project samples/auto-harness -c Release
dotnet test --project tests/Dougong.Evolution.Tests -c Release
```

示例走实际Agent、JsonlAgentStore、JsonlMessageFeedbackStore和新入口：确定性模型在无检查证据时声称完成，示例负反馈被关联到运行，生成一项CompletionCheck方案；再次处理去重。它不调用远程模型、不激活方案，也不证明Agent质量改善。测试另覆盖SDK补丁路由、错误混装、未完成与未知结果、反馈损坏、隔离不同任务、并发去重、额度和取消。

应用能力包执行、统一晋级门槛和SDK仓库验证现已实现，详见[完整接线及边界](auto-harness-lifecycle.md)。仍不将这些机制视为已证明有效的完整自主进化系统。

## 前一阶段验收记录（2026-12-09）

Evolution测试67/67、内核与架构测试198/198；完整解决方案Release构建零警告错误，pack及既有API兼容检查通过。无项目引用、全新包缓存的消费程序在原已打包Agent上同时通过Skill自动晋级和新反馈入口验收，实际DLL哈希与指定包一致。本地包已更新，未发布。见 验收记录 (`../artifacts/evolution-sdk/acceptance.json`)。没有新增远程模型调用或Skill修复批次。


## 整包与基座路径验收（2026-12-10）

三块已落地：整包版本/真实装配/回滚；质量、时间、token、费用和行为回归的统一门槛；SDK补丁实际生成及隔离仓库验证。Evolution测试106/106、内核与架构测试198/198，完整解决方案构建零警告错误，本地pack及既有API兼容检查通过。全新缓存、无ProjectReference的消费程序在原Agent包上通过整包进化与实际Runtime配置。详见[接线与限制](auto-harness-lifecycle.md)和验收记录 (`../artifacts/evolution-sdk/acceptance.json`)。

完整示例使用确定性模型接缝和显式构造的SDK回归fixture，实际运行了Agent、工具、会话与反馈、整包评测/激活/回滚、Git副本、.NET构建和前失败后通过的回归检查。这证明两条路径可执行，不证明真实业务或生产SDK自进化已经有效。历史Skill实验记录与否定结果保持独立。
