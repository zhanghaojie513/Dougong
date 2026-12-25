# 可执行 Harness 扩展与交付

`Dougong.Evolution` 将可执行扩展、源码补丁验证、真实行为评测及交付连接为一个可记录的流程。当前第一个执行契约是 `submission-continuation.v1`：扩展根据宿主提供的执行事实，决定是否请求一次仅提交的续行。宿主负责实际模型调用、工具权限、原任务预算和持久提交；扩展返回 `true` 不等于已经提交，更不等于任务修复成功。

## 完整路径

```text
固定源码与评测计划
  → 原版真实任务评测
  → 仅开发观察生成代码 diff
  → 固定提交双 clone：构建、回归检查
  → 内容寻址的可执行 ZIP
  → 候选真实任务评测
  → 原质量／逐检查／资源门槛
  → 一次性保留验收
  → 按计划激活或保留待采用候选
  → 可消费 Package + 本地 PR 草稿材料／宿主交付适配器
```

`ExecutableHarnessCampaign` 复用 `HarnessEvolutionEngine` 的门槛，不另写一套宽松判定。基线不完整、候选质量无改善、旧通过检查回归、用量未知或资源超限，都会阻止交付。模型不能修改评测器、构建命令、必需检查或晋级标准。

## 包与执行接口

`HarnessAssetKind.ExecutionExtension` 的内容为 `HarnessExtensionReference`，包含包 SHA-256 和契约版本。包独立于声明式配置，不能把脚本直接塞入 SystemPrompt 或 ContextPolicy 代替扩展。

ZIP 内含 manifest、宿主指定的 .NET worker DLL、runtimeconfig 与所需依赖；manifest 为每个文件记录 SHA-256。创建包和执行前都校验包哈希与文件清单，限制大小、重复名称及路径。修改内容会改变包哈希，也会改变引用它的整包版本。回滚整包可恢复旧引用；宿主须保留被引用的旧包。

worker 从标准输入读取一条 `HarnessExecutionCheckpoint` JSON，标准输出只能返回：

```json
{"continueSubmission": true}
```

输入字段为 camelCase，包括原生终态、是否截断、是否已提交、当前代码哈希、已用请求数、原请求上限、续行次数、剩余秒数及所需保留时间。输出没有编辑、调用任意工具、宣布通过或重置预算的权限。

```csharp
var extension = HarnessExtensionPackages.OpenLocalProcess(packageDirectory, reference);
var decision = await extension.DecideAsync(checkpoint, cancellationToken);
if (decision.ContinueSubmission && HarnessExecutionBoundary.AllowsContinuation(checkpoint))
{
    // 宿主再次读取当前预算／代码哈希，在原截止时间和原请求额度内调用仅提交路径。
    // 只有真实工具执行和持久化成功后才能生成提交凭证。
}
```

宿主必须把这个 hook 接入自己的执行器；仅调用 `PinnedHarnessSession.CreateRuntime` 不会自动给任意工具赋予“提交”的领域语义。历史任务适配器已在 `ObserveWithHandoffAsync` 中接入：扩展实际运行后才进入已有的 submit_source 工具路径，且执行扩展耗时也占原任务时间。

`HarnessExecutionBoundary` 在扩展之外强制保留约束：已有提交时不续行；必须原生 Completed；共享请求数未耗尽；最多两次续行；剩余时间不低于宿主保留量且至少十秒。实际续行保持输出 256、禁止代码编辑和原总请求预算。宿主在执行扩展之后还须重新检查实时预算，不能沿用已过期的时间快照。

`OpenLocalProcess` 是显式授权的本地进程适配器，限制输入输出与执行时间，移除常见凭证环境变量。它不是 OS 沙箱；对不可信候选代码，宿主应提供容器或 VM 适配器并执行相同 `IHarnessExecutableExtension` 契约。

### 通用可执行插件契约（`agent-plugin.v1`）

除进程内单钩子 `submission-continuation.v1` 外，SDK 现支持通用可回收插件契约 `HarnessExtensionContracts.AgentPlugin`（`agent-plugin.v1`）：

- 插件程序集实现 `IHarnessAgentPlugin`，可提供受策略过滤的 `IAgentTool`、执行前 `IToolInterceptor`、每回合动态 `UserContext` 及 `EvaluateCompletionAsync` 完成检查。
- `LoadedHarnessPlugin.LoadAsync` 校验包与文件 SHA-256 后，在可回收 `AssemblyLoadContext` 中加载唯一插件类型并在 `DisposeAsync` 时卸载清理。
- `PinnedHarnessSession.CreateRuntimeWithPlugin` / `EvaluateCompletionWithPluginAsync` 强校验会话绑定的扩展哈希，禁止插件遮蔽宿主工具 ID、绕过 `HarnessToolPolicy.AllowedToolIds` 或覆盖宿主检查项。
- 配合 `AgenticExecutablePatchPlanner` 可将 `AgenticPatchCampaign` 直接接入 `ExecutableHarnessCampaign`（设置 `Contract = HarnessExtensionContracts.AgentPlugin`），并以 `HarnessHostActivationGate` 在宿主显式确认后通过 CAS 激活新版本。

## 编排与恢复

`ExecutableHarnessCampaignPlan` 固定：

- 源码仓库、完整提交和可修改文件。
- 宿主构建／回归命令及预声明的原版、候选退出码。
- worker 产物目录、入口及允许打包的文件清单。
- 原版／候选使用的真实评测计划、保留集身份、质量和资源门槛。

`IExecutableHarnessPatchPlanner` 只接收固定源码与开发观察，不接收保留结果。`ChatExecutableHarnessPatchPlanner` 是实际模型生成器；候选编译与评测在模型之外执行。用量由提供方／宿主计量，不能从生成文本读取。

模型返回完整的变更文件内容，`HarnessSourceEdits` 根据固定原文生成规范 diff。模型不负责 hunk 行数；宿主不会修补模型代码或重放旧失败响应作为新成功结果。

每个 campaign ID 只能绑定一份计划，并以独占锁防止并发重复执行。记录包括固定源码、模型提案、验证结果、候选包引用、评测结果、阶段和交付请求。

- 已结束的 campaign 返回原结果，不重跑模型或任务。
- 中断的评测保留原始结果；不自动重跑并替换批次。
- 已通过验收但交付中断时，保持 `DeliveryPending`，可只恢复交付，不重复消耗保留集。
- 新计划必须新建独立批次；旧数据集改名不能视为新保留集。

## 交付边界

`LocalHarnessChangeDelivery` 在行为验收通过后输出实际可消费 ZIP、整包配置、补丁、构建检查日志、验收结果和 `pull-request.md`。最后写入 `delivery.json` 作为完成标记；重复调用不会启动评测。

这是一条本地 Package 与 PR 草稿材料交付路径。`IHarnessChangeDelivery` 供宿主接入 GitHub、GitLab 或内部制品库。当前默认实现不会 push、创建远程 PR、合并或发布 NuGet；没有远程 URL 时不会声称已经创建 PR。

## 验证

机制测试实际构建并执行 worker，验证开发与保留评测、回归拒绝、包篡改、共享预算边界、交付恢复和冻结计划身份。测试中的合成计量不作为真实效果证据。

```bash
dotnet run --project tests/Dougong.Evolution.Tests -c Release
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- executable-harness-check
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- executable-harness-run
```

真实命令使用现有环境配置，Actor 固定 Flash，代码提议教师固定 Pro，均为 Anthropic 协议且关闭 thinking；凭证不写入计划。批次冻结在 `artifacts/auto-harness-executable/batch-1/`，同一批不可重跑覆盖。沿用质量增益 0.05、耗时比 1.5、token 比 1.25、每题 420 秒／12 请求／2 构建／2 公开检查。货币价格未知，沿用已有不启用价格门槛的 PLAN 计量，未虚构费用。

旧 v6 截断回放加新模型续行仅证明集成与提交行为，不会替换原 v6 结果，也不作为修复质量、全新任务或独立保留验收。

本轮实际结果和原始证据位置见[可执行 Harness 验证记录](../spike/Dougong.Evolution.Experiment/RESULTS-executable-harness.md)。

## 独立样本采集与冻结

`truncation-collect-run` 为固定候选增加独立样本采集。它预先写入 8 次任务顺序和分组，在原 420 秒／12 请求／8192 输出额度下运行，保存所有结果，不因结果好坏换题或补跑。模型生成器不会读取新采集数据，候选包哈希也不会随采集改变。

采集器在执行停止后、独立验收前保存代码快照、最终终止原因、原生终态、持久提交状态、用量和原剩余预算。开启采集只增加宿主证据，不增加模型提示或工具权限。

```bash
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- truncation-collect-run
python3 spike/Dougong.Evolution.Experiment/executable-harness/freeze_samples.py \
  artifacts/auto-harness-executable/sample-collection-1
```

冻结器核对模型配置、每次 HTTP 的精确用量、快照哈希和真实 store 中 submit_source 的声明／开始／完成顺序。构造测试、已用于候选生成的检查点、未知用量、原预算耗尽及中途截断后已提交的记录，均不能作为新的可恢复截断失败。所有尝试及排除原因都会写入清单。

开发与检查点验证按任务族分组；每组至少需要一个独立截断失败和一个正常通过保护样本。样本不足时也冻结原始结果，但状态为 `FrozenInsufficientIndependentFailures`，不进入候选评测、原保留集验收或晋级。此处采集的是既有历史题的新会话，不声称获得了新的修复任务族。

首批采集与冻结结果见[真实截断样本采集记录](../spike/Dougong.Evolution.Experiment/RESULTS-truncation-collection.md)。冻结后使用 `freeze_samples.py <目录> --verify` 只读复核，不重复调用冻结命令覆盖清单。

CLI／ACP 的持续检查点、宿主证据核验及有条件自动冻结／评测／交付／隔离激活见[真实长任务接入](live-auto-harness.md)。默认通用会话只记录观察，领域成功判定仍由宿主提供。
