> **范围核查更新：** 最初目标是openJiuwen Auto Harness，本文描述其中的Skill机制，不代表完整进化系统。当前能力与缺口、本轮新增的反馈证据入口及应用/SDK双层路由见 [Auto Harness核查与接入](auto-harness.md)。真实Skill改善仍未成立。

# Skill 版本管理与自动进化

`Dougong.Evolution` 现在提供可直接集成的版本管理能力：导入快照、校验哈希、显式激活、回滚和会话版本绑定。现在还提供宿主显式调用的有限轮自动优化和自动晋级。安装包不会启动后台循环，实际晋级由宿主提供的行为评测把关。

## 一键验收

在仓库根运行，无需模型 Key：

```bash
bash scripts/check-evolution.sh
```

脚本构建并测试模块，运行真实 Agent/dispatcher 集成示例，打出本地 NuGet 包，再用**无项目引用、全新包缓存**的消费程序安装并运行该包。已有 `artifacts/final` 包不会被覆盖，也不会发布到 NuGet。

也可以单独运行示例：

```bash
dotnet run --project samples/evolution-manual -c Release
```

示例依次验证：导入不自动生效；人工激活 A 后旧会话使用 A；激活 B 后新会话使用 B；回滚后再新建会话使用 A；重开之前绑定 B 的会话仍使用 B。模型接缝是确定性实现，工具调用走实际运行时，不代表真实模型效果评测。

## 宿主接入

引用 `src/Dougong.Evolution/Dougong.Evolution.csproj`，或安装自行打包的 `Dougong.Evolution`。模块仅依赖 Agent，不引用具体 provider、Kernel 或桌面端。

```csharp
using Dougong.Evolution;

// 选择模型写权限以外的宿主目录。
var root = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "Dougong", "evolution");
var versions = new SkillVersionStore(root);
var version = await versions.ImportFileAsync("skills/repository-repair/SKILL.md");
var active = await versions.GetActiveAsync(version.Name);

// 这是宿主审批后的明确动作；导入本身不会激活。
var approved = await versions.ActivateAsync(
    version, active?.Revision ?? 0, "已审阅，人工批准此版本");

var pinned = await versions.BindSessionAsync("持久会话 ID", version.Name);
// dispatcher/runtime 由宿主创建。
dispatcher.Register(pinned.CreateTool());
runtime.SystemPrompt = hostSystemPrompt + "\n" + pinned.CatalogText;
```

绑定工具使用 `skill` ID，替代普通 SkillTool，不要重复注册两个同名工具。该最小适配器每个绑定对象对应一个 Skill；不要为同名技能再配置另一份可变 `runtime.Skills` 目录，以免目录与实际加载版本不一致。

恢复会话时必须传入原 SessionId。绑定记录持久化，之后的激活和回滚不会改变它。需要使用当前激活版本时，应明确创建新会话。模型侧加载只读取已经校验过的内存副本；重新打开绑定会再次检查磁盘内容，损坏时拒绝加载，不悄悄切换版本。

## 激活、回滚与冲突

```csharp
var current = await versions.GetActiveAsync(version.Name)
    ?? throw new InvalidOperationException("尚未激活");
var restored = await versions.RollbackAsync(
    version.Name, current.Revision, "人工回滚最近一次切换");
```

每次实际切换递增 Revision，调用者必须提供刚读到的 expectedRevision。过时版本号会抛出冲突，即使内容已经从 A→B→A，也不能用第一次 A 的版本号覆盖后续状态。多个宿主进程使用同一目录时，文件锁与原子指针替换共同保护写入。

激活当前相同版本是幂等操作，不递增 Revision。首次激活没有可回滚目标；回滚交换当前与上一版本，再次回滚会切回。需要其他历史版本时，用 `ListVersionsAsync` 找到版本并显式激活。没有自动重试覆盖别人的决定。

## 数据边界

快照按精确 UTF-8 字节的 SHA-256 寻址，保留 BOM 和换行差异；文件名、哈希、长度和声明名均在读取时核对。发布后的快照不由此 API 覆盖。活跃指针和绑定使用原子文件替换，临时内容不作为有效版本。

目录应由宿主管理，不放在模型可写范围。哈希校验不是签名或身份认证：拥有存储目录写权限的人可以重写整套记录。这里保证正常 API 写入下的版本一致性和原子可见性，不承诺网络文件系统分布式事务或断电后的目录元数据耐久性。

最小版本不删除旧快照、绑定或锁文件，也没有自动垃圾回收。所有旧绑定继续引用自己的快照，宿主可以在明确停止相关会话后另行制定保留策略。

详细 API、目录布局与限制见 [包说明](../src/Dougong.Evolution/README.md)，完整接线代码见 [示例](../samples/evolution-manual/Program.cs)。

## 自动优化与自动晋级

```csharp
var engine = new SkillEvolutionEngine(versions,
    new ChatSkillCandidateGenerator(hostChatClient), hostTaskEvaluator);
var plan = new SkillEvolutionPlan("repository-repair", "fresh-holdout-v1", "build-tests-v1",
    developmentTasks, validationTasks)
{
    MaximumRounds = 3,
    Repeats = 2,
    MaximumTaskExecutions = 128,
    Promotion = SkillPromotionMode.Automatic,
    ProtectedFragments = ["需要完整保留的核心指令"]
};
var result = await engine.RunAsync(plan, cancellationToken);
```

先导入并激活初始版本。每个集合至少两条任务，任务 ID 必须互斥。宿主实现 `ISkillTaskEvaluator`，为每次请求创建独立上下文/工作区，执行实际任务和检查，保留产物，再返回 `SkillTaskResult`。预期答案仅放在评测器。未完成的构建、运行或评审应返回 `Completed=false`；完成结果必须附证据引用。SDK 无法判断宿主是否伪造评分，不能把模型自评文字当作可靠验收。

流程依次执行裸模型与原版开发基线、最多三轮候选生成和开发评测、终版与原版的留出对照。生成器只收到开发失败、当前文本和保护片段；它拿不到留出题目和结果。每轮需给出一个失败证据支持的假设，连续两轮拒绝即停止。已全部通过的开发集不再改写。

保留条件是评测完整，对当前最佳版和裸模型逐题逐次不退步，并且通过数增加；默认也接受通过数相同但内容更短，可用 `AllowShorterTie=false` 关闭。开发结果会跨轮复用，因此不是统计显著性检验。留出验收要求原版和候选全部执行完毕、逐题逐次不退步，不额外要求留出严格提升。

留出集按 Skill 名称和宿主稳定的 `EvaluationSetId` 持久占用；一旦开始验收，即使取消、失败或中断也不能重用。宿主必须提供真正的新留出集，不能改 ID 重跑旧题。验证题和结果不会回流生成器。原版/候选执行顺序在重复轮次间交替，宿主须保证模型、工具、预算一致。主观评审须由宿主把产物单独交给看不到版本的评委；仅靠随机 TrialId 不构成完整盲评。

验收通过时，`Automatic` 模式用起始 Revision 原子激活候选。中途有人工或其他运行切换版本，返回 `ActivationConflict`，不覆盖、不重试。`CandidateOnly` 只返回通过验收的候选。失败、退步、取消或评测不完整不晋级；旧会话继续锁定原版本。仍可显式回滚。整包路径上的 `ContinuousAutoHarness` 可按宿主健康样本回滚本监督器晋级的版本；Skill 手动路径仍由宿主决定是否接入该监督器。

初始及候选自动优化文本上限为 32 KiB，完整 frontmatter（包括路由/身份）与保护片段保持不变，不允许新增 references/scripts/assets 路径；暂不自动重写多文件能力包。计划集合会在运行前复制冻结。调用次数、轮次、重复次数和总时长均有上限。回调必须负责停止自己的工作进程；SDK 超时停止等待不会强制终止宿主进程。

运行日志在 `runs/<id>/journal.json`，占用记录在 `evaluations/`，包含任务和证据引用，目录应由宿主管理。若原子激活已经提交而最终日志写入失败，返回的晋级结果保留并附日志故障原因，不谎报回滚。

## 示例与实际结果（2026-12-09）

```bash
# 无需密钥，完整确定性闭环
dotnet run --project samples/evolution-auto -c Release
# 已配置 DOUGONG_PROVIDER_BASE/MODEL/PROTOCOL/KEY 后，进行真实模型调用
dotnet run --project samples/evolution-auto -c Release -- --live --output <新的结果目录>
```

真实示例使用 `mimo-v2.6-flash`、Anthropic 协议，显式 `thinking.type=disabled`。模型执行和候选生成都走真实调用，宿主用精确数值检查持续时间换算输出。合计 10 次任务执行 + 1 次候选生成：裸模型开发 2/2；故意写错的原版开发 1/2、候选 2/2；原版留出 0/2、候选 2/2。自动晋级至 Revision 2，旧会话仍绑定原版。见 实际运行结果 (`../artifacts/evolution-sdk/auto-live/result.json`)。

这是故障注入的集成验收：证明自动路径可运行，不能证明 Skill 跨任务泛化，也不能说明候选优于裸模型。没有把历史研究中的未通过候选自动启用到生产。

借鉴 [Darwin Skill 3.0.2](https://github.com/alchaincyf/darwin-skill)（alchaincyf / 花叔，MIT）的真实产出、裸模型基线、开发集生成、单假设有限轮、短版平局和留出验收设计。Darwin 原流程仍需人工检查点；这里按用户要求转换为预配置宿主门槛，没有直接复制上游代码，也未实现其文档打分、三评委投票、Git 和成果卡片流程。

## 交付验收

- Release 完整解决方案构建：零警告、零错误。
- Evolution 测试：106/106，新增反馈证据入口、应用/SDK路由及并发去重覆盖；原有测试继续覆盖版本管理，以及自动晋级、拒绝、逐题退步、留出占用、并发占用、并发人工切换、超时取消、只生成候选、开发/留出隔离和生成器协议。
- 现有内核与架构测试：198/198。
- 手动 Agent/dispatcher 示例、自动进化示例通过。
- 无 ProjectReference、全新缓存的包消费程序通过，包含自动晋级；兼容 `artifacts/final` 中原有 Agent 包。
- 本地包未发布，没有修改原 SDK 版本和既有 API 基线。

验收环境为 macOS arm64 / .NET 11。可用 `bash scripts/check-evolution.sh` 复现无需模型的验收。完整结果和源码哈希在 acceptance.json (`../artifacts/evolution-sdk/acceptance.json`)；已发布的正式包为 `Dougong.Evolution 0.2.0-alpha.6`，本地复核产物为 Dougong.Evolution.0.2.0-alpha.6.nupkg (`../artifacts/final/Dougong.Evolution.0.2.0-alpha.6.nupkg`)。


## 真实历史任务接入

历史执行器现已接入 SDK，入口和边界见 [接入说明](../spike/Dougong.Evolution.Experiment/sdk-history/README.md)。首轮实际运行四道开发题的裸模型/原版基线，共八次修复、63 次模型请求。原版整题通过 3/4；裸模型有一次 180 秒超时未提交，SDK 因基线不完整返回 `IncompleteEvaluation`，没有生成候选或晋级，也没有消费两道保留题。不能把本轮解释为候选有效。详见 [真实历史验收结果](../spike/Dougong.Evolution.Experiment/RESULTS-sdk-history.md)。


随后经用户授权冻结了第二批，调整实验执行器的响应余量和提交保留阶段。十六次修复均明确提交，基线八次完整评测；实际生成并评测两版候选，第一版存在提交后的验收执行超时，第二版与原版同为整题2/4，SDK返回 `NoImprovement`，未晋级、未使用保留题。两批成绩分开，见 [第二批真实Skill结果](../spike/Dougong.Evolution.Experiment/RESULTS-sdk-history-v2.md)。


## 整包与SDK基座路径

非Skill能力包的实际装配、统一质量/资源/回归门槛，以及SDK补丁生成和隔离仓库验证现已接入。旧Skill引擎保留，新的通用路径不依赖把非Skill资产伪装成SKILL.md。详见[执行闭环](auto-harness-lifecycle.md)。
