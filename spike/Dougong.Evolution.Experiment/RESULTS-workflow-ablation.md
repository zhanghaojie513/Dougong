# 编译优先工作流的独立配对

2026-12-08。本轮完成两道开发题各两轮、两种工作流共八次固定运行。两组均有两次整题通过，均为 3/4 次看到行为反馈；编译优先另有一次 12 轮耗尽未提交。三个可评分配对零改善、零退化，不满足运行前的采用规则，保留现有工作流。

这是原 Skill 下的工作流实验，没有生成新 Skill，也没有改变计数规则或增加预算。结果不证明编译优先在所有任务上有害，但不支持在当前配置中采用它。新保留评测及原最终留出均未调用模型。

## 唯一受控变化

保持原版 Skill `2F9C18A83DD2E4C0DE3F0A33BEDD831C6BE8D8CC01B104B56CB56DCEBA64F004`、系统提示、工具/schema、计数、源文件/合同/驱动和提交协议不变。只替换 transient terminal reminder 中的一段建议：

- current：沿用 `verify_examples already builds. Fix actual diagnostics; syntax validity or build success is not behavioral success.`
- compile-first：先用现有独立 build 额度处理编译诊断；编译干净或独立 build 用尽后，再用 verify_examples 获取行为反馈，保留提交请求并遵守全部原有限制。

实际每轮提示仍含相同动态状态、轮次/验收计数和最终独立提交提醒。Skill 正文没有改成“编译优先”，工具实现也没有改成“编译失败不扣验收”。这是整段工作流建议的比较，实验段落更长，不能分离篇幅与顺序建议的独立贡献。

仍为 Flash / Anthropic / thinking disabled，180 秒、12 请求/轮、8192 输出上限、独立 build 2 次、verify_examples 2 次，每次 verify 仍先扣额度再构建。最多四次模型侧构建尝试（两类工具各二次），没有放宽警告/语法/哈希检查。

为注入条件而新增实验入口和一个可选 reminder 参数，RunnerHash 为 `628BD5D75B3BE730814640C06BF64CAD7542888824282BC251398DCF784D3BDB`。两组都重新运行于同一二进制，既有基线不并入本轮。SDK/解析器/原始工具/基础提示/提交代码与上一正式批次保持一致。

- current policy SHA-256：`8E104E647109C720CED1DDEDC52F0322790C4BA1730FC4C2721BE0F991B26297`
- compile-first policy SHA-256：`9770E4C58C7FAF150C6BD87221BD7600DB53583F05F85FDCD9F7341027ED48E5`

原提示 (`../../artifacts/evolution/20261208-092707-workflow-ablation-46edc1a8/current-policy.txt`)、实验提示 (`../../artifacts/evolution/20261208-092707-workflow-ablation-46edc1a8/compile-first-policy.txt`)、冻结 manifest/方案 (`../../artifacts/evolution/20261208-092707-workflow-ablation-46edc1a8/manifest.json`)。

## 预定方案与指标

仅选择 expanded fixture revision 2 的 workspace-gates 和 resource-base，都是 development、属于同一 file-coordination family，不能宣称两类独立能力。每题两轮，第一轮 current→compile-first，第二轮反向；每次新工作区/会话，使用历史旧版，不传递其他尝试结果。

八次与规则在模型结果前写入 manifest，不改提示/任务、不追加或选择性补跑。主要过程指标是“该次模型是否至少看到一条非 build 的公开行为检查”；同时报告最终整题通过、编译/行为失败、未评分、成本和终结协议。修复改善/退化只统计双方都提交评分的配对。只有全部可评分、行为反馈次数增加、至少一对最终改善且零退化才考虑后续采用；本轮不自动激活。

## 八次结果

| 任务 / 轮次 | 条件 | 请求 | 模型阶段秒数 | 行为反馈 | 最终结果 |
|---|---|---:|---:|---|---|
| workspace-gates / 1 | current | 12 | 99.82 | 无 | 构建失败 CS0111，原始 0/2 |
| workspace-gates / 1 | compile-first | 9 | 90.71 | 有 | 5/8 |
| workspace-gates / 2 | compile-first | 12 | 150.11 | 无 | 未提交，未评分 |
| workspace-gates / 2 | current | 12 | 113.05 | 有 | 7/8 |
| resource-base / 1 | current | 9 | 41.96 | 有 | 7/7 |
| resource-base / 1 | compile-first | 11 | 51.25 | 有 | 7/7 |
| resource-base / 2 | compile-first | 8 | 55.21 | 有 | 7/7 |
| resource-base / 2 | current | 10 | 48.91 | 有 | 7/7 |

CS0111 属于重复成员/签名构建错误，0/2 是宿主 public/acceptance 各有一条 build 失败，不能当作两条已执行行为案例。未提交样本没有运行宿主最终验收，也不依据它的工作文件猜测本应通过多少。

| 指标 | current 四次 | compile-first 四次 |
|---|---:|---:|
| 可评分 | 4 | 3 |
| 整题通过 | 2 | 2 |
| 已评分失败 | 2 | 1 |
| 未提交未评分 | 0 | 1 |
| 实际获得行为反馈 | 3 | 3 |
| 请求 | 43 | 40 |
| 模型阶段总秒数 | 303.74 | 347.28 |
| 独立 build 执行 | 1 | 5 |
| verify 中编译失败 | 1 | 0 |
| 全部模型侧构建尝试 | 5 | 8 |
| 最终哈希有公开验证记录 | 3 | 3 |

不能用 compile-first 的 2/3 对 current 的 2/4 宣称成功率提升；前者另有一次未提交，按全部尝试，两组都只有两次通过。三个有效配对是资源键题两对共同通过、锁题第一对共同失败，零改善零退化；锁题第二对因一方未提交不参与修复配对统计。

锁题第一对确实从无行为反馈变为有，但第二对反向丢失一次，主要过程指标净持平。verify 的编译失败减少，不等于有效反馈或最终修复改善：模型可能改用独立 build，或根本没有走到 verify。编译优先累计构建尝试更多、请求较少而耗时更高，不宣称效率改善或统计显著性。

## 未提交与评分失败的界限

编译优先锁题第二轮的原始终态为 `ToolRoundLimitReached`，Failure=null，耗时 150.11 秒；12 次请求均 HTTP 200 且有终止信号。最后一次响应调用 apply_edits，未按该轮保留的独立 submit_source 完成。不是 provider/网络失败或 180 秒超时。

宿主历史报告将这类样本统称 infrastructure-failed，但本轮进一步明确为“轮次耗尽未提交”。未补跑、未伪造 Completed、未用宿主替它提交，也未事后评分。已评分与未评分严格分列。

两个工作流均未修好锁题：compile-first 第一轮漏掉路径别名和共享记账回收，current 第二轮漏掉共享记账回收。不能将这些不同最终失败直接归为一个稳定 Skill 根因，也不能只凭提示意图推断模型遵从了步骤。

## 核查和决定

构建零警告/零错误，自检 47/47，工作流检查 14/14，运行内工具/边界/原子编辑/语法/提交检查 53/53，分析器负向检查 9/9。两题历史前后控制符合预期；保留集入口在 provider 调用前拒绝。

审计确认：实际 SkillTool 返回原始正文；同题初始消息与工具 schema 除 reminder 外一致；每个请求中的 reminder 与冻结条件及当时源码/验收状态精确匹配。model-profile 仅条件标签、工作流版本/哈希不同，系统/Skill/模型/预算/工具配置相同。成功提交的源码、回执、末个独立 submit_source、宿主源码/驱动均一致，提交后没有模型调用。

83 次修复请求均 HTTP 200、显式 disabled、8192 输出上限、有终止信号，未观察到 thinking 事件。未出现新保留题/原最终留出特有标识，文本日志未检出密钥模式。这些是有限制的工件审计，不是所有信息泄漏或隔离的证明。程序、实验源码、分析源码及两份策略留有快照。

决定 (`../../artifacts/evolution/20261208-092707-workflow-ablation-46edc1a8/decision.json`)：保留 current，不采用本次 compile-first 提示。未生成第三候选，未修改工具预算或提交协议，未激活、改版本/API 基线、提交或发布。新评测题和原最终留出模型调用为零。

后续如果继续，应把“编辑是否准确响应诊断”“最后一轮仍编辑导致未提交”“锁状态与回收逻辑”分别作为可验证问题。当前证据不支持继续靠加长流程提示或扩大总预算解决它们；若引入提交工具限制或编译/验收计数变更，需要新的独立协议与校准，不能回算本批未提交样本。

证据：原报告 (`../../artifacts/evolution/20261208-092707-workflow-ablation-46edc1a8/report.json`)、配对及行为反馈分析 (`../../artifacts/evolution/20261208-092707-workflow-ablation-46edc1a8/workflow-ablation-analysis.json`)、配置连续性 (`../../artifacts/evolution/20261208-092707-workflow-ablation-46edc1a8/configuration-continuity.json`)、边界/未提交核查 (`../../artifacts/evolution/20261208-092707-workflow-ablation-46edc1a8/boundary-audit.json`)、分析器负向检查 (`../../artifacts/evolution/20261208-092707-workflow-ablation-46edc1a8/analysis-negative-checks.json`)。

```bash
# 完成批次的复核，不调用模型。
python3 spike/Dougong.Evolution.Experiment/corpus-next/analyze_workflow_ablation.py artifacts/evolution/20261208-092707-workflow-ablation-46edc1a8
python3 spike/Dougong.Evolution.Experiment/corpus-next/check_workflow_analysis.py artifacts/evolution/20261208-092707-workflow-ablation-46edc1a8
```
