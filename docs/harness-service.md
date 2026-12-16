# HarnessService 持续进化服务

从 Dougong.Evolution 0.2.0-alpha.7 起，宿主可以用 HarnessService 统一管理目标、评分、真实请求、开发集回放、验证、交付与回滚。需要 .NET 11。示例代码见 [Git 变更分类](../samples/auto-harness-live/ChangelogAcceptance.cs) 和 [工具导出](../samples/auto-harness-live/ServiceAcceptance.cs)。

## 接入

每个业务、模型配置和工具版本使用独立的私有持久目录。宿主提供稳定配置标识、初始能力包、独立参考答案、校准正反例，以及可以重放的工具与审批器。模型、工具、参考答案源或规则发生变化时换目录。工具必须适合重复执行，宿主负责隔离，避免回放支付、发送、写入等副作用。

```csharp
// client、baseline、approver、meter、tools、ct 和三个业务样本由宿主提供
var options = new HarnessServiceOptions(directory, configurationId,
    "Return semantically identical JSON with mandatory field items.",
    baseline, new("""{"items":[]}""", ["""{ "items": [] }"""], ["{}", "invalid"]));
var service = await HarnessService.OpenAsync(options, client, meter, tools, approver, ct);
await service.ReserveAsync(holdoutA, ct);
await service.ReserveAsync(holdoutB, ct);
var reply = await service.ServeAsync(sessionId, liveExample, ct);
if (reply.Evaluation.Passed) Deliver(reply.Output);
var cycle = await service.AdvanceAsync(ct);
```

- 每条 HarnessExample 包括稳定的 Key、Prompt、Reference。仅首次登记保留输入，调用方不能用保留输入服务用户。实际请求以会话固定版本执行，重复任务可再次服务但同一修订号仅计一次。每个请求都是独立的单轮任务。
- 后台运行使用 `await service.RunAsync(TimeSpan.FromSeconds(30), Observe, ct)`，宿主负责生命周期和异常报告。也可由计划任务单次调用 AdvanceAsync。每个目录运行一个工作进程。模型调用使用宿主提供的 IChatClient，必须提供每次请求的完整用量。meter 将 UsageDetails 转为币种 PLAN、含缓存的 token 数。未计算货币成本。
- 目标和比较器说明用于生成评分契约。SDK 内置精确文本、JSON 语义和逐行必含词，支持通过 Comparisons 注册版本化纯函数。模型只选规则。宿主的正反例独立校准，拒绝遗漏基线强制检查、重复 JSON 属性、缺计量和截断。基线的 RequiredChecks 可包含 reference、json、field:字段名，指定 LosslessTool 后还有 source。工具直出只适用于宿主授权的完整结果。
- 只允许把可留存和可发送给模型的数据放入目录。examples、executions、store 和 delivery 包含明文任务、参考结果、回答、策略或运行记录。SDK 不提供加密和异地备份。停机后备份整个目录，恢复到新目录并复核配置及版本，保留原件。运行时需另行提供模型配置。按业务制订保留周期。
- 宿主须检查 Evaluation.Passed 才能下发结果。对缺乏可信参考或可校准判据的开放式任务，不能从正常结束推断成功。通用服务不会自行修改仓库或发布远程 PR。SDK 本体修复由 [SdkSourceCampaign](../src/Dougong.Evolution/SdkSourceCampaign.cs) 独立接收固定提交、允许文件和可复现的失败检查，宿主显式授权交付。

## 不可放宽的门槛

当前修订最近 10 个独立请求至少 3 次失败，需要 10 条完整开发输入及 2 条未用保留输入。冻结后只用开发证据生成一轮策略。可以修改提示、已有 Skill 正文、收窄工具、改变工具执行顺序或结果交付。无工具的分组策略读取一行标题及制表符分隔的键和标签，输出输入键前缀组成的分类数组，碰撞和不适用的输入回退至原生输出。

开发原版和候选各 10 次，通过后保留各 2 次。开发平均质量至少加 0.05，保留质量不下降，原有检查逐项保护。两个阶段分别要求耗时比不超过 1.5，token 比不超过 1.25。每任务 420 秒、12 请求、输出上限 8192。每轮最多 24 次执行、1 小时、300 万 token，契约生成 token 从上限扣除。失败或中断不自动重用已领取保留输入。通过后读回评测日志与 ZIP，核对版本再原子晋级。受管候选最近 10 次出现至少 3 次故障则回滚，旧会话仍绑定原修订。

## 2026-12-16 本机实测

glm-5.3-flash，Anthropic Messages，关闭 thinking。运行于隔离目录，使用仓库实际资料。文档索引通过 10/10，源码清单通过 8/10，均未触发优化。首轮 Git 分类的提示候选未改善，未晋级。新增通用分组执行器后，模型从开发证据选择分组策略并生成键长、类别映射和默认类别。第二轮使用独立的 60 条 Git 提交，按每题 5 条冻结。宿主依据 Conventional Commits 类型和项目规则生成可信参考。

| 阶段 | 原版通过 | 候选通过 | 原版耗时 → 候选耗时 | 原版 token → 候选 token |
|---|---:|---:|---:|---:|
| 开发 | 0/10 | 10/10 | 27.59 → 32.27 秒 | 4199 → 4241 |
| 保留 | 0/2 | 2/2 | 8.67 → 8.56 秒 | 907 → 1068 |

运行 17563dd3602146e88a3569d759b4949a，共 23256 token，契约生成另计 236。SDK 交付 harness.zip 并晋级到修订 2。独立副本以另 50 条提交完成 7 个正常请求和 3 个注入截断，回滚到原策略，修订号 3。重启恢复 Monitoring。未向用户桌面部署。样本规模有限，不证明其他任务也有相同增益。

本机归档复核无需调用模型。脚本从 Git 对象重建预期结果，检查输入分离、逐项门槛、用量、包和回滚。

```bash
python3 samples/auto-harness-live/audit_service.py artifacts/auto-harness-sdk/service-changelog-v2 artifacts/auto-harness-sdk/service-changelog-v2-drill
```
