# 冻结第二候选的独立验证

2026-12-07。固定两道验证题各两轮、原版与第二候选各一次，共八次，全部明确提交并评分。两版都通过 2/4，零改善、零退化。按运行前冻结的规则，候选没有展示验证集收益，继续保留原版，不激活候选，不进入最终留出或 SDK 扩展。

这不证明候选在所有任务上无效；它只说明开发集 3/4 对 1/4 的收益，没有在本次独立验证的整题通过指标上重现。不能合并开发与验证成绩宣称提升，不能根据本次验证结果继续改写候选。

## 运行前固定的候选、次数与规则

第二候选保持开发阶段冻结的 `F845D1963DDC04F0C361A713E6F6D153969A23019E2F6FC4AE6C20F97A0E2462`，正文未修改、未生成新候选。原版为 `2F9C18A83DD2E4C0DE3F0A33BEDD831C6BE8D8CC01B104B56CB56DCEBA64F004`。候选来源仍标记 development，验证是独立的评测范围，不重标生成来源。

两道任务沿用原 catalog 的 validation 划分，没有根据开发或验证结果移动任务。每题第一轮原版→候选，第二轮候选→原版；全部新工作区、新会话，不提供其他样本结果。每次只允许目标文件写入，依赖只读，驱动不可读，模型只使用本题公开反馈；acceptance 在明确提交冻结后由宿主运行。题内 public/acceptance 与任务级 development/validation/final-holdout 是不同划分。

单次仍为 Flash / Anthropic / thinking disabled、180 秒、12 请求/轮、8192 输出上限、两次独立构建与两次公开验收上限。没有改变运行时、工具、语法保护、系统/工作流、提交协议或预算。

为了从 development 选择切换到 validation，新增固定候选与 split 选择入口，程序重新构建。RunnerHash 为 `0F62B09264D7CF439983267AFF56BF9638233619DFC2834F8074F1FDE9EE189F`。源码差异仅为 `Program.cs`、`CorpusExperiment.cs`、`CorpusCandidate.cs` 的选择/固定候选校验及相应检查；逐次运行、编辑工具及工作流文件与上一轮相同，SDK/解析器/任务 catalog/提示/预算哈希连续性已核对。两版同时使用新二进制，没有拿旧开发原版充当验证对照。

运行前写入 validation-plan.json (`../../artifacts/evolution/20261207-091811-corpus-validation-paired-a0b0865e/validation-plan.json`) 和 判定规则 (`../../artifacts/evolution/20261207-091811-corpus-validation-paired-a0b0865e/validation-decision-policy.json`)：固定八次、不自适应补跑或修改；只有所有尝试可评分、至少改善一对且零退化、候选通过数更多，才保留后续单独授权最终评测的资格。持平不算收益。本轮不自动激活或评测最终留出。

## 八次结果

| 任务 / 轮次 | 版本 | 请求 | 模型阶段秒数 | 最终结果 |
|---|---|---:|---:|---|
| preset-unknown / 1 | 原版 | 8 | 39.09 | 8/8 |
| preset-unknown / 1 | 第二候选 | 8 | 30.69 | 8/8 |
| preset-unknown / 2 | 第二候选 | 8 | 42.48 | 8/8 |
| preset-unknown / 2 | 原版 | 9 | 54.75 | 8/8 |
| overflow-specificity / 1 | 原版 | 8 | 30.94 | 8/10 |
| overflow-specificity / 1 | 第二候选 | 6 | 32.12 | 8/10 |
| overflow-specificity / 2 | 第二候选 | 10 | 70.78 | 9/10 |
| overflow-specificity / 2 | 原版 | 7 | 50.47 | 8/10 |

| 版本 | 尝试 | 可评分 | 整题通过 | 失败 | 未评分 | 请求 | 模型阶段总秒数 |
|---|---:|---:|---:|---:|---:|---:|---:|
| 原版 | 4 | 4 | 2 | 2 | 0 | 32 | 175.25 |
| 第二候选 | 4 | 4 | 2 | 2 | 0 | 32 | 176.08 |

四对为两对共同通过、两对共同失败，零改善、零退化。候选第二轮某题的 9/10 相比原版 8/10，多通过一个题内检查，但仍未整题通过；没有事后更换晋级指标，也没有把检查项当成独立任务。请求相同、耗时接近，不宣称效率改善或统计显著性。

## 执行和证据检查

八次提交的最终哈希都经过公开验收且公开检查 3/3；两版仍都各有两次最终 acceptance 失败。公开通过不能推导完整合同已满足。相较开发批次，本批候选没有工具拒绝，原版一次语法拒写；两版各有一次在编辑前验证已知失败的原始代码。候选的执行表现不能倒推为 Skill 因果效果，也不改变以最终评分判断收益的规则。

构建零警告/零错误，自检 47/47、候选/选择边界检查 19/19、运行内适配器检查 53/53、分析器负向检查 8/8。验证题历史旧版/修复版控制全部符合预期；未使用真实模型校准/改动这些驱动。

另外验证了最终留出选择和非冻结候选会在 provider 调用前被拒绝，候选生成命令拒绝验证报告。分析器保留 development 默认并要求显式 `--split validation`，仍可复核旧开发批次。

各次模型配置（除 SkillHash）、同题完整初始消息与工具 schema 一致。实际加载内容、候选父版本/材料哈希、五个程序集哈希、源码回执、最后独立 submit_source 与宿主评分副本均匹配，提交后没有模型调用。64 次修复请求均 HTTP 200、显式 disabled、有终止信号，未观察到 thinking 事件，没有未提交或基础设施失败样本。

生成请求另做独立边界核查：它仍未包含验证或最终留出标识；本次修复请求允许本题验证资料，但未出现最终留出任务/目标文件/特有案例标识。未检出密钥模式。这是有限的标识/模式检查，不是所有泄漏的证明。最终留出未运行，候选未激活，没有版本/API 基线修改、提交或发布。

## 决定与后续边界

最终决定 (`../../artifacts/evolution/20261207-091811-corpus-validation-paired-a0b0865e/decision.json`)：继续保留原版；第二候选不满足本轮晋级规则，不消耗最终留出。两道 validation 已用于模型评测，后续不能再称它们为未见任务，不能用其失败案例优化后再在同一划分宣称独立验证。

首期 A 已完成“候选生成—开发配对—独立验证”的一次闭环，但没有拿到独立收益证据，首期 B 不启动。如果继续研究，应先确定是否收集新的开发任务与独立评测任务，并冻结新的实验协议；不继续添加针对本验证题的 Skill 提示，也不把预算/工具修改混入 Skill 收益比较。

证据：manifest (`../../artifacts/evolution/20261207-091811-corpus-validation-paired-a0b0865e/manifest.json`)、完整评分 (`../../artifacts/evolution/20261207-091811-corpus-validation-paired-a0b0865e/report.json`)、配对分析 (`../../artifacts/evolution/20261207-091811-corpus-validation-paired-a0b0865e/paired-analysis.json`)、执行分析 (`../../artifacts/evolution/20261207-091811-corpus-validation-paired-a0b0865e/workflow-analysis.json`)、配置连续性 (`../../artifacts/evolution/20261207-091811-corpus-validation-paired-a0b0865e/configuration-continuity.json`)、选择变更核查 (`../../artifacts/evolution/20261207-091811-corpus-validation-paired-a0b0865e/selection-change-audit.json`)、边界核查 (`../../artifacts/evolution/20261207-091811-corpus-validation-paired-a0b0865e/boundary-audit.json`)、负向检查 (`../../artifacts/evolution/20261207-091811-corpus-validation-paired-a0b0865e/analysis-negative-checks.json`)。程序集、实验与分析代码留存于同目录的快照。

复核不调用模型：

```bash
python3 spike/Dougong.Evolution.Experiment/corpus/analyze_pairs.py artifacts/evolution/20261207-091811-corpus-validation-paired-a0b0865e --split validation
python3 spike/Dougong.Evolution.Experiment/corpus/check_pairs_analysis.py artifacts/evolution/20261207-091811-corpus-validation-paired-a0b0865e --split validation
python3 spike/Dougong.Evolution.Experiment/corpus/analyze_workflow.py artifacts/evolution/20261207-091811-corpus-validation-paired-a0b0865e --split validation
python3 spike/Dougong.Evolution.Experiment/corpus/audit_development_boundary.py artifacts/evolution/20261207-091811-corpus-validation-paired-a0b0865e --split validation
```
