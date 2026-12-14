# 真实长任务采集与有条件自动评测

CLI REPL、ACP 的实际会话入口以及子任务入口已接入 `HarnessLiveCapture`。采集沿用当前请求的提示、工具和额度，不重发模型请求、不注入训练提示，不把原生 Completed 当作提交或任务成功。

## 实际记录

默认目录为工作区 `.dougong/harness-live/`。可用 `DOUGONG_HARNESS_CAPTURE_DIRECTORY` 指定宿主存储目录；`DOUGONG_HARNESS_CAPTURE=0` 可关闭。目录在装配时解析，运行中不随工作目录漂移。

- `progress/<观察ID>/request-*.json`：每次模型请求结束后的暂存检查点。即使之后任务中断，也保留此前已发生的事实。
- `observations/<观察ID>.json`：回合最终观察。默认记录超过 30 秒的任务，以及任何带 length 终止原因的回合。
- 暂存检查点不参与样本计数；最终观察仍须独立验收。

记录包括会话／回合身份、原生结果、是否完整枚举或取消、每次请求的终止原因、实际模型／协议／输出额度、提供方报告的 token 字段和响应流哈希。不持久化用户输入、模型正文、思考内容或工具参数。原会话 store 由宿主按既有规则管理。

捕获失败只记录诊断，不改变真实任务的原生结果。`EnumerationCompleted` 表示事件枚举结束；它不表示任务成功。宿主在真实提交后提前结束枚举时，可以保留 `NativeOutcome=null`，通过真实提交证据独立确认完成，不能补写一个原生 Completed。

## 观测不能直接晋级

默认 CLI 接线写入原始观察，**没有把任意聊天回合自动当作可评分任务，也没有默认启动付费优化工作器**。例如只读代码审查没有 submit_source 合同，不能仅凭 length 自动认定它属于代码提交恢复任务。

提交型领域可使用 `SubmissionStoreSampleVerifier`：宿主返回本回合的 `IAgentStore`、明确的记录范围、精确源文本、提供方用量证明和独立任务检查。验证器重新核对：

- store 的会话身份和持久化级别，以及连续的本回合记录。
- 当前源文本哈希与检查点一致。
- submit_source 单调用声明、开始、成功完成的顺序及全部哈希。
- 无遗留未对账工具调用，不把本地凭证或模型声明替代持久提交。
- 无提交的失败确有原生 Completed 记录；未知终态、未知用量不补零。

宿主负责检查器的真实性和准确的提供方计量。验证器只读取已有证据，不调用模型或补跑任务；没有权威领域验收时返回 null，观察保持未合格状态。

## 自动冻结与后台工作器

`HarnessLiveCampaign` 实现采集 sink。`RecordAsync` 只持久化观察并唤醒工作器，不等待模型评测。宿主托管 `RunWorkerAsync` 的生命周期；它读取新观察，也会在迟到的领域验收到达后重新核验。

注册 `HarnessLiveCampaignPolicy` 时须固定：原版、候选整包、模型、协议、实际输出额度、开发／验证任务族、生成阶段使用过的源哈希、质量和资源门槛。示例门槛沿用本项目值：

```csharp
policy = policy with {
    ActorModel = "mimo-v2.6-flash",
    ActorProtocol = "AnthropicMessages",
    ActorMaximumOutputTokens = 8192,
    Gates = new() {
        MinimumDevelopmentQualityGain = 0.05m,
        MaximumDurationRatio = 1.5m,
        MaximumTokenRatio = 1.25m,
        RequireCostMetrics = false // 本项目价格未知，沿用 PLAN 计量。
    }
};
```

两组都达到预先规定的独立失败和正常保护样本数量后，工作器自动冻结清单及哈希。相同会话、重复证据、跨组共享源、生成阶段已使用源及配置不匹配的观察不能解锁评测。标准提交阶段的已知 256 输出上限可以保护真实已提交的正常样本，但不能被用来制造 length 失败；失败样本的终止请求必须保持 8192 主额度。

冻结前、评测前及交付恢复前都重新核对宿主证据。冻结后新观察不能修改该批数据。原始观察、未合格记录仍保留，不因它们未入选而删除。

`MeasuredLiveHarnessPipeline` 复用现有 `HarnessEvolutionEngine`：

```text
开发原版／候选配对
  → 原质量／逐检查／资源门槛
  → 一次性验证集原版／候选验收
  → ValidatedCandidate，尚不激活
  → 宿主交付，取得与已验收候选匹配的凭证
  → CAS 激活宿主指定的隔离库
```

保留证据按宿主提供的稳定证据哈希在同一 `HarnessBundleStore` 内逐条认领：改名或部分替换已消费集合都不能重用。预检发现重叠时不启动任务；并发竞争在开发门槛通过后、首次保留评测前原子认领。开发失败不消耗保留证据；认领后中断仍保留消费状态。

候选在采集前固定；本流程不再调用生成器或根据验证结果修改候选。真实任务执行和模型配置由注册的 `IHarnessBundleEvaluator` 装配，必须与冻结策略一致；SDK 不会猜测任意领域的任务成功条件。

实际接入形态为：

```csharp
var verifier = new SubmissionStoreSampleVerifier(lookupHostOwnedTaskProof);
var pipeline = new MeasuredLiveHarnessPipeline(bundleStore, policy,
    sameConfigurationEvaluator, deliverAcceptedChange, stateDirectory);
var campaign = new HarnessLiveCampaign(captureDirectory, policy, verifier, pipeline);
var capture = new HarnessLiveCapture(campaign, policy.ConfigurationId,
    TimeSpan.FromSeconds(30));

var client = capture.WrapClient(providerClient);
var runtime = capture.WrapRuntime(createRuntime(client));
var worker = campaign.RunWorkerAsync(hostLifetimeToken);
// 宿主执行真实任务，并在关闭时取消 hostLifetimeToken、等待 worker 退出。
```

这是宿主 API 装配示例；领域函数必须来自宿主，不能用模型断言填充。`ReadRunJournalAsync` 可读取已记录的完整评测材料，交给既有 Package／PR 交付适配器，不再次执行任务。

## 中断和交付恢复

有限采集宿主应在预定尝试或采集预算结束时调用 `CompleteCollectionAsync(reason)`。样本达标仍走完整门槛；不足则持久结束为 `CollectionClosedInsufficientEvidence`，工作器退出，重启和迟到样本不能重开同一 campaign。默认 CLI 被动采集与这种有限评测批次不同，宿主不能把预算用尽后的批次永久留在等待状态。

评测开始前写入持久 claim。进程中断、未知用量或未完成任务不会被静默重跑替换；状态保留为 InterruptedEvaluation 或原引擎拒绝结果。交付失败或取消则保留已通过的评测，只恢复交付；在交付完成前不激活。交付凭证哈希不匹配时继续等待，不把错误包激活。

激活使用原修订号 CAS。并发变更时不会覆盖现有版本；激活后进程中断可通过本 campaign 的原因、候选哈希和修订号核对，避免重复切换。默认实现没有开远程 PR、合并或发布权限。

## 本次实测

当前完整状态和适用性结论见[Auto Harness 决策记录](../spike/Dougong.Evolution.Experiment/RESULTS-auto-harness-decision.md)。以下两批的历史等待状态已另行收口为证据不足；原任务结果不变，尚未证明候选真实改善。

四个新增独立场景的后续批次见[场景扩展结果](../spike/Dougong.Evolution.Experiment/RESULTS-live-diversity.md)：四个不同历史修复提交，每题一次，四条真实提交与完整用量均通过；自然截断失败仍未达标。新增来源与运行方式见[场景目录](../spike/Dougong.Evolution.Experiment/corpus-live/README.md)。

提交型真实长任务的后续接线与八次运行见[提交合同接入结果](../spike/Dougong.Evolution.Experiment/RESULTS-live-submission.md)：八条持久提交证明及完整分项用量通过，取得六条正常保护样本；没有合格自然截断失败，未解锁配对或晋级。

见[真实长任务采集结果](../spike/Dougong.Evolution.Experiment/RESULTS-live-harness.md)。已观察到真实 length 信号，但尚无足够的独立、完整用量且领域验收合格的提交失败，因此本轮没有真实晋级。没有运行一个在聊天结束后继续付费调用模型的独立常驻进程；采集随宿主真实任务执行，工作器由接入宿主管理。
