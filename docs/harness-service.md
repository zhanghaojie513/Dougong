# HarnessService 持续进化服务

从 Dougong.Evolution 0.2.0-alpha.7 起，宿主可以用 HarnessService 统一管理目标、评分、真实请求、开发集回放、验证、交付与回滚。需要 .NET 11。示例代码见 [Git 变更分类](../samples/auto-harness-live/ChangelogAcceptance.cs) 和 [工具导出](../samples/auto-harness-live/ServiceAcceptance.cs)。

## 统一目标和反馈路由（源码版）

在已配置模型、评测器、用量计量和独立交付目录的 AutoHarness 上使用以下入口。宿主登记可用能力和验收任务。模型只接收开发证据，不能选择验证命令、扩大工具权限或自行合并 PR。

```csharp
var runtime = new AutoHarness(store, model, evaluator, meter, deliveryDirectory);
var goal = new HarnessGoal("quality-01", "Improve task completion and preserve existing behavior")
{
    BundleName = "application",
    Examples = development,
    ReservedExamples = reserved,
    Source = HarnessSourceTarget.DotNet(trustedCheckout)
};
var result = await runtime.RunGoalAsync(goal, ct);
```

- 只给 BundleName 时执行 Expert。要求存在已激活基线。两组各需 2 至 16 个不同任务。省略 ReservedExamples 时按提示摘要排序平分 4 至 32 个样本。默认只交付候选。明确设置 Promotion 为 Automatic 才尝试按原修订激活。导出工具另需 ExportableTools 和运行宿主授权。Skill 创建要求原策略已经允许 skill。
- 只给 Source 时执行 Meta。DotNet 从固定提交发现一个根解决方案和 tests 下 1 至 15 个项目，适用 Microsoft.Testing.Platform。先在原版运行，退出码 2 的项目作为开发失败，已通过项目作为回归保护。通过项目无法证明缺陷已完整修复。需要独立缺陷样例时用 HarnessSourceTarget 分别登记开发与保留检查，见[真实宿主](../samples/auto-harness-live/SelfEvolution.cs)。定位依据为失败信息中的源码路径和文件名对应符号，范围限 src 下至多六个 C# 文件。无定位时不生成。验证后可通过显式注入的 ISdkPatchDelivery 交付草稿。只对可信仓库使用，本地克隆不提供操作系统沙箱。
- 同时登记两者时直接调用按顺序执行两条路径，交付相互独立，Verified 表示所请求的候选均通过验证。使用 `runtime.Observe(root, diagnoser, goal)` 得到已接入两条处理路径的调度器，调用 RunOnceAsync 或 RunLoopAsync 时按反馈聚类选择路径。应用未提供 Examples 时自动提取会话任务。普通 Agent 请求不会隐式调用付费模型优化或推送代码。
- 目标 ID 在交付目录内唯一。重复调用读取已完成阶段，源代码固定在首次记录的提交。更换目标、版本或交付授权应使用新 ID。中断在外部调用与写回之间时仍需核对回执。相同保留证据不能反复用于调参。
- 消费端调用 `await store.ImportPackageAsync(zipPath, trustedHash, ct)`，使用可信交付记录中的 SHA-256。SDK 检查版本、评测与包内容，导入后按宿主策略单独激活。摘要无法代替对发布者的信任。

[第 60 批评测、受限条件及脱敏回执](auto-harness-history/study-60/README.md)

## 仓库回放入口（源码版）

使用 `AutoHarness.ForRepository(store, optimizer, sandbox, meter, deliveryDirectory)` 创建实例，照常调用 `OptimizeAsync(plan)`。完成检查须包含 behavior，仓库评测器仅返回这一项。宿主实现 `IRepositorySandbox`，负责隔离执行、固定快照及测试树、追踪目标覆盖和生成编辑。模型只应接触允许公开的任务上下文。SDK 不自动执行工作目录里的任意代码。

`ReplayAsync` 收到 null 时从干净快照开始，收到变更标识时仅应用该变更。原始事件中的 Changed 表示当前输入提交改过的测试。由旧通过调用组合的检查设置 Relation，保持 Changed 为 false，同一关系下不同输入使用不同 Id。每组失败派生检查至少要有两个覆盖目标的通过输入，另须存在覆盖目标的未改原始通过测试。测试不够时跳过生成。完整复现和撤销验证通过仅支持本次条件修复判断，不能单独产生跨仓正奖励。执行沙箱、事件身份和覆盖跟踪是信任边界。

[样例](../samples/auto-harness-live/Discovery55.cs)提供 Python 仓库桥接。[第 55 批](auto-harness-history/study-55/README.md)的旧调用配对在样例侧执行，SDK 核验回放事件，未内置通用跨语言定位器。

### 跨文件调用与可逆干预（源码版）

在同一仓库入口实现 `IRepositoryInterventionSandbox` 即可启用。宿主在每个 `RepositoryTestReplay.Calls` 记录本次实际进入的生产方法和跨文件直接调用，方法标识用仓库相对路径加冒号和限定名。原仓库预期失败的测试在生成前重新启用，标记 `Reactivated`，全程保持身份。断言失败使用 `AssertionError`。宿主应排除测试框架格式化失败时产生的调用。

SDK 至多选 5 个方法，调用 `SuppressAsync` 在隔离副本中逐个干预，不可执行时返回 null。每次可用干预要独立重放两次，再恢复原版核验。只有原通过测试在同一方法和调用路径上稳定出现断言失败，才能支持相同路径上恢复的失败项。断言对实现敏感并不能证明期望值符合需求。

启用调用记录后，`RepositoryAttempt.EditedMethods` 须声明整个原子修改中的方法。宿主在每次重放中独立测量实际修改清单并填写同名字段。每个被改方法必须在修改前后的目标测试中都出现。缺少清单、丢失敏感路径、改变测试契约或回滚失败均无法通过。旧宿主不提供调用记录时沿用原路径。SDK 负责判定，跨语言追踪、编辑和隔离仍由宿主执行。[第 57 批](auto-harness-history/study-57/README.md)保留一次只通过部分隐藏测试的条件修复。

### 独立失败样例与逐文件撤销（源码版）

提供调用记录或实现干预接口的宿主可以为失败目标提供旧断言或有独立期望侧的执行关系。旧断言的实际调用写入 `RepositoryAssertion.Method`，原始失败位置写入 Failure。SDK 从旧失败项中寻找同一方法、不同测试和输入、来源互不相交的样例。无法定位的失败和命中同一生产文件的其他失败会阻止放行。经追踪落在其他文件的旧失败须保持原始状态和失败指纹。不同输入仍可能固化同一个错误，判断范围限于已回放的业务契约。

`RepositoryTestReplay.Relations` 接收双侧运行观测。宿主从原有测试实际执行过的等式获得关系，记录种子测试、规范化输入和输出摘要、输入来源，以及被测侧和期望侧的生产调用足迹。SDK 在生成前冻结这些观测，要求不同输入各有来源、至少两个具有不同期望值的通过对照、两侧文件无交集，并重复干预被测侧。每个原失败输入和至少一个通过对照的实际值须对干预敏感，期望值及其调用足迹须保持稳定。单纯给事件设置 Relation 或观察两个方法输出碰巧相同，只能作为线索。

通过生成门后，`HarnessEvaluationRequest.RepositoryEvidence` 含失败测试标识、命中的调用和受保护的期望来源文件。候选须修复全部冻结的失败样例，覆盖所在的被测侧，并保留原有通过项。候选触及期望来源文件或改变期望投影时，评测器拒绝放行。逐文件撤销时，关系失败还须复现原始实际值。Python 样例从显式标量等式和旧测试声明的参数中抽取观测，支持范围可见 [observed59.py](../samples/auto-harness-live/transfer59/observed59.py)。

多文件候选还需实现 `IRepositoryFileReplay.WithoutFileAsync`。每次从原版应用候选中除指定文件外的全部编辑，回传实际修改清单和变更标识 `omit:<path>:<change>`。每个文件独立撤销两次，必须稳定重现受该文件影响的原目标失败，保留其他测试契约。两个文件的协同需要共享同一个撤销失败样例，并在该样例的原版与完整补丁中都保留直接调用边。所有编辑文件须由这类边连通。额外崩溃、文件冗余或无法验证时返回 unverified-coordination。最多核验 16 个文件。[第 58 批](auto-harness-history/study-58/README.md)记录实际弃权和生成组结果。

### 原有断言与成本控制（源码版）

仓库回放可以在 `RepositoryTestReplay.Assertions` 提供当前快照的原始断言。宿主需将精确输入、接收者状态和环境编码到 Input，Origins 包含共享夹具、数据和代码来源。由目标计算的期望还要包含 Target。无法判断来源时不要构造独立来源。原版失败项只能在断言确实是失败位置时绑定 Failure 指纹，后续重放保持原始断言不变。

默认评测器比较两次观测，排除待审断言本身、共享来源及目标来源。至少两份来源互异的其余证据一致才支持或质疑旧断言。存在争议时暂缓生成。仅当原有失败测试的全部已提供断言得到支持且失败位置匹配，才将它加入原有变更测试和派生检查之外的修复目标。该判断依赖宿主提供的来源准确性，不能自动取消旧检查。

仓库优化轮次被拒、没有新增通过任务，且本轮生成和规划已消耗至少一批基线的 token 时，默认结束本次探索。实验派发计算每单位保留输入成本时，无效编辑的用量仍计费。离线派发结果与限制见[第 56 批](auto-harness-history/study-56/README.md)。

## 默认评测与经验记录（源码版）

通过 HarnessService.AdvanceAsync、AutoHarness.OptimizeAsync 或 HarnessEvolutionEngine.RunAsync 发起的优化都会进入同一个评测引擎。普通请求不会因此额外调用优化模型。项目服务有私有和派生测试时，会在新的 JS 解释器中逆序复跑已提交代码，执行时间计入原有预算。两组不重叠的检查都从失败恢复且没有回归，才记录为 Corroborated。它表示两组检查都改善，仍可能共享错误假设。

宿主实现 IHarnessBundleEvaluator 时，可以在 HarnessTaskEvaluation.BehaviorProbes 中为每个输入提供实际输出、原有期望、目标依赖来源和各独立参考的输出与来源。只传规范化标识或摘要，不传客户数据。输入、输出、每个来源标识均限 256 字符，每次评测至多 128 个输入。选择此路径应设 Repeats ≥ 2。比较器要求两次以上稳定复现，原版和候选的参考证据不能改变。排除与目标共享来源的参考后，剩余参考须一致，且至少两份来源互不相交。缺失、冲突或波动会阻止该候选通过。未提供此可选证据时仍执行原有的必需检查、资源限制与一次性验证。不能把未提供参考的测试保留认作已证实修复。

宿主负责真实记录数据、代码与生成器的共同来源。两个文件名或两次模型请求不能证明独立性。引擎无法从伪造或遗漏的来源信息中推断真实关系。可用 HarnessCorrectness.Compare 单独复核。Supported、Disputed、Unknown 分别表示支持旧期望、独立结果与旧期望冲突、无法判断。Disputed 不会自动修改断言。开发轮判断在运行日志 judgments 中，验证集不写入学习历史。

每个能力包、评测器、目标和币种的本地记录以写锁与原子替换持久化，保留最近 256 次尝试。运行日志 learning 记录策略、开发结果和 token 计量。相同开发干预出现已记录的回归或反证后，后续轮次不再为它运行候选评测。生成请求的实际用量仍计费。负面经验会进入优化器提示。无领域标识时仅提供本能力包内的建议；有 TaskDomains 时，正向跨域建议至少需要两个其他来源各有净节省，去掉最大收益来源仍能覆盖无法归属的生成开销。收益估算只比较开发回放和提案 token，不代表完整运行的现金收益。未知用量不产生正向建议。建议不能跳过一次性验证或授权部署。

[第 54 批评测](auto-harness-history/study-54/README.md)包含独立实验派发器的负结果。该实验选择器不参与默认产品派发。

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
