# 独立历史缺陷任务集 v1

2026-12-07。本目录新增六个真实仓库历史缺陷，开发、验证、最终留出各两题。它们来自六个不同的修复提交和六个不同的目标文件。先前已反复使用的 SkillDiscovery/CSV 任务不在新划分内。

当前已完成任务合同、来源锁定、行为驱动和历史对照，并接入多任务修复入口。初始 v1 基线一次完整提交通过 9/9、三次未完成；v2 增加严格参数解码与 `apply_edits`，四次基线一次有效提交 8/9；v3 再加入提交前语法检查；当前 v4 增加 submit_source，四次均明确提交并可评分：两次通过（9/9、7/7）、两次失败。随后按固定 v4 对每题追加三次独立重复；后台作业题新三次均失败，合并为五次四败一过。具体错误不同，只有任务级失败信号。其后完成两轮开发候选，第二候选已完成固定验证对照，未证明收益；最终留出仍未进行模型评测。详见 [v1 开发集基线记录](../RESULTS-corpus-development.md) 、[v2 基础设施修正](../RESULTS-infrastructure-v2.md) 、[v3 语法检查](../RESULTS-syntax-v3.md) 、[v4 显式提交](../RESULTS-submit-v4.md) 和 [固定配置重复](../RESULTS-repeat-v4.md)。现有 `history-run` 仍是原 SkillDiscovery 单题命令。

## 固定任务划分

| 任务 | 组件问题 | 修复提交 | 任务划分 | 旧版检查 | 修复版检查 |
|---|---|---|---|---:|---:|
| shell-home | 家目录展开被误判为工作区内导航 | `fc866ac` | development | 5/9 | 9/9 |
| job-retention | 后续启动清掉未显式读取的已结束作业 | `3a65819` | development | 4/7 | 7/7 |
| preset-unknown | 无人值守预设绕过未知权限的入口审批 | `2f91a89` | validation | 5/8 | 8/8 |
| overflow-specificity | 含糊 token 文案误触发上下文溢出识别 | `91247f8` | validation | 5/10 | 10/10 |
| stream-disposal | 消费方提前结束流时用量账目消失 | `7df79b9` | final-holdout | 5/8 | 8/8 |
| session-busy | 被写租约占用的日志误报为序号损坏 | `8fda228` | final-holdout | 5/8 | 8/8 |

表中为每次运行的检查数，不把同一题的多个边界用例当成多个任务，也不把“不同组件”宣称为统计独立性。此规模仍然很小，不能据此估算广泛业务成功率。

划分在任何新任务模型评测前确定，按修复提交与目标文件分组，不能根据模型结果移动题目。不同题的历史版本来自同一仓库演进，因此不是完全隔绝知识的来源；版本可能包含其他组件的已修复代码，但实际工作区只提取本题目标和显式依赖。禁止把完整历史仓库、其他题目或修复后版本交给修复模型。

每题还分 `public` 和 `acceptance` 两组检查：前者供未来修复时反馈，后者由宿主在提交冻结后执行。这个**题内检查划分**不同于上表的**任务级划分**。最终留出任务需整体保留，不应提前向优化器提供其任务、代码或反馈。

## 来源与可复现性

[catalog.json](catalog.json) 锁定每题的完整父提交/修复提交、Git blob、SHA-256、目标路径、任务合同、依赖、驱动哈希、精确案例名称及历史旧版预期失败项。目标文件直接从 Git 提取，未人工注入缺陷，也未只截取修复函数。

所有支持文件同样从固定历史提交提取，并确认在本次修复前后 blob 不变。只有目标文件随 before/fixed 控制切换；编译不引用当前 Dougong SDK，也不以桩类替换被测组件。stream-disposal 使用固定版本 `Microsoft.Extensions.AI.Abstractions 10.11.0`，其假客户端只提供确定性的流输入，实际记录逻辑来自历史 UsageLedger。job-retention 启动真实的短进程；session-busy 用真实 FileShare.None 租约验证，不满足分享语义的平台会明确报环境失败。

驱动同时保留应允许和应拒绝的行为、正常路径及失败路径，避免简单全部拒绝/全部启用通过。仍是有限行为案例，不等于完整 API 兼容性或恶意代码隔离证明。没有执行模型提交或隐藏的真实业务代码。

驱动使用 `.cs.txt` 扩展名，避免被现有实验工程递归编译。对照器在独立目录将其恢复为 Driver.cs，使用 net11.0 编译目标与固定依赖。不会改写当前 SDK 文件或原实验工作流。编译及驱动进程不会继承名称包含 KEY/TOKEN/SECRET 的环境变量；它们仍按当前账号权限执行，并非 OS 沙箱。

## 模型入口

```bash
# 不调用模型，检查开发题在 C# 适配器内的历史对照和工具权限。
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- corpus-check

# 固定 Flash / Anthropic / thinking disabled；沿用既有 provider 环境配置。
# 两道开发题，各重复两次，每次独立会话，不把前次结果传给模型。
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- corpus-run development 2
```

原版基线与候选生成入口仍只接受 development。配对入口额外允许 validation，但固定第二候选哈希与两轮次数；最终留出在 provider 调用前被拒绝。每个工作区只允许编辑该题目标文件，支持文件只能读取；宿主驱动不能读取，公开工具不接受 acceptance 选择器。`apply_edits` 可将同一代码快照的多处行区间一次提交，使用单个哈希，整批校验后写入；旧哈希、重叠或非法范围拒绝整批写入。单处 `replace_lines` 保留。当前三个编辑工具均在提交前解析候选 C# 代码，语法错误拒写并返回候选行列诊断，不消耗公开验收次数；语法检查不能代替构建和行为验收。当前以 submit_source(source_hash) 的独立调用确认终结，冻结副本并验证提交日志，然后停止模型调用，在新目录用固定依赖和驱动重新构建/验收。回执不代表成功；未修好的明确提交会评分为失败。没有提交的预算耗尽和流解码失败不计作有效行为失败。旧样本不回算。

## 运行宿主对照

默认只检查开发任务，不调用模型：

```bash
python3 spike/Dougong.Evolution.Experiment/corpus/check_corpus.py
```

宿主可显式检查全部历史对照；这只运行已知历史版本，不代表已消费最终留出任务的模型评分：

```bash
python3 spike/Dougong.Evolution.Experiment/corpus/check_corpus.py --split all --repeats 2
```

每个任务编译两个历史版本，每个版本分别执行 public/acceptance，各重复两次。必须精确匹配案例顺序、布尔结果及旧版失败名称；修复版必须全部通过。编译、运行或来源锁定失败均返回 2。成功返回 0 只证明这些历史对照满足预期。

`FrozenWorkflow` 锁定 `budget-reminder.v1` 的源码哈希、策略哈希、原静态系统哈希与 180 秒/12 轮预算。新适配器应复用该工作流，不基于本题修复或验收输出添加提示；适配器和任务级工具授权必须单独标识，不能与原单题实验混作相同配置。

## 本次证据

最终记录：report.json (`../../../artifacts/evolution/20261207-024451-corpus-controls-372ac0e1/report.json`)、catalog 快照 (`../../../artifacts/evolution/20261207-024451-corpus-controls-372ac0e1/catalog.json`)。六题、48 组对照全部满足预期，修复版两次均为 50/50，旧版两次均为 29/50。

首次校准保留在 初始 report.json (`../../../artifacts/evolution/20261207-024308-corpus-controls-e938f82b/report.json`)：overflow-specificity 的旧版还会误判一种限流文案，初始预期失败清单漏了该项。仅补正预期旧版失败名称，未改变驱动、输入、行为期望、任务划分或历史代码；修正后重新完成整组两次对照。整个过程无模型调用。

开发集已接入，v1-v4 的初始各四次基线均保留；v4 随后按预定次数追加每题三次独立重复。后台作业题取得任务级反复失败信号；下一步仅依据开发资料提出一个通用候选，并在固定配置下配对评测，不能宣称单一错误或显著性已经证明。探索性候选不等于改善证据；只有公平对照才支持候选收益。验证集用于有限选择，最终留出仅在候选与配置冻结后评测。候选生成与配对入口现已实现；仍不进入 SDK 扩展阶段。


## 开发反馈候选与配对

```bash
# 仅接受两份完整 v4 开发原版报告；一次独立无工具请求，只生成一个候选。
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- corpus-propose <report-1.json> <report-2.json>

# 检查候选身份、内容哈希、元数据及交叉顺序，不调用模型。
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- corpus-pair-check

# 固定两题各两轮、每轮原版与候选各一次，共八次；仅 development。
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- corpus-paired development <candidate.json>

# 在完整运行及 runner-snapshot 留存后验证配置、实际加载和提交证据。
python3 spike/Dougong.Evolution.Experiment/corpus/analyze_pairs.py <paired-directory>
```

候选保持 name/description 不变，只改变 Skill 正文；原版不激活候选。候选与父版本哈希在启动和每次运行前校验；每题按 AB/BA 交叉顺序执行，工作区与会话各自重建。新候选注入代码改变 RunnerHash，因此必须同时重新运行原版，旧 v4 样本只作为开发反馈，不能冒充本次同配置对照。

生成器只提取两道开发题的合同、全部十次状态及失败项/编译诊断，不传入修复后代码、其他任务或本会话。题内 acceptance 的开发反馈可用于训练，但不能代表任务级留出效果。生成结果包含对开发题语义的针对性提示，其跨任务价值仍未知。分析只在双方均提交评分的配对中统计改善/退化，另报所有尝试、未评分、请求与耗时；不按中途结果补跑或改写候选。

本次唯一候选与八次配对已完成：原版 2/4，候选 1/4，零改善、一退化，保留原版。完整证据与限制见 [RESULTS-paired-development.md](../RESULTS-paired-development.md)。

已完成八次运行的只读流程诊断，见 [执行与预算诊断](../RESULTS-workflow-diagnosis.md)：未生成第二候选，继续保留原版。

第二轮已完成：[第二候选配对结果](../RESULTS-paired-development-r2.md)。开发对照原版 1/4、候选 3/4，两改善零退化；冻结候选供后续验证，当前不激活，验证与最终留出未运行。


## 冻结第二候选的独立验证

```bash
# 不调用模型，核对验证题历史控制。
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- corpus-check validation

# 只接受 F845D196... 冻结候选；固定两题 × 两轮 × 两版，共八次。
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- corpus-paired validation <second-candidate.json>

# 完整运行后复核，显式指定验证 split，默认仍是 development。
python3 spike/Dougong.Evolution.Experiment/corpus/analyze_pairs.py <validation-directory> --split validation
python3 spike/Dougong.Evolution.Experiment/corpus/check_pairs_analysis.py <validation-directory> --split validation
python3 spike/Dougong.Evolution.Experiment/corpus/analyze_workflow.py <validation-directory> --split validation
python3 spike/Dougong.Evolution.Experiment/corpus/audit_development_boundary.py <validation-directory> --split validation
```

验证入口只改变任务选择，运行前冻结 validation-plan.json；新增程序需两版同时重新运行，开发成绩不并入验证。生成器仍拒绝验证报告，不使用验证反馈生成新 Skill。每次修复只能获得本题合同、旧版代码、固定依赖和公开样例反馈；宿主只在提交冻结后评分 acceptance。validation 属于独立任务集，题内 public/acceptance 是另一层划分，公开反馈不等于把其他验证任务提供给模型。

本次固定规则在首个评分结果前落盘：所有样本可评分、候选至少改善一对且零退化，才保留进入后续单独授权的最终评测资格；否则继续保留原版，持平不能证明收益。无自适应补跑、改候选、改工具/预算或自动激活。最终留出没有新增入口。

独立验证已完成：[验证结果](../RESULTS-validation.md)。两版均 2/4，零改善零退化；继续保留原版，不进入最终留出或 SDK 扩展，不用验证反馈改写候选。
