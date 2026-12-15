# 逐案例反馈隔离的固定对照

2026-12-09。已实现逐案例子进程隔离、具名超时和后续结果回收，校准 12/12 通过。四次真实开发运行全部完成，整题通过零次：整组模式两次耗尽轮次未提交、未评分；隔离模式两次提交后编译失败。没有完整可评分配对，不满足预定采用规则，默认仍使用整组反馈，隔离功能仅保留为实验选项。

本轮没有新增 Skill、重试、自动激活或运行保留评测。锁题仍未修好。校准证明了反馈恢复机制，不证明修复收益。

## 实现与比较范围

独立目录 `corpus-gates-feedback/` 继承开发 fixture v3 的 12 个案例。驱动只增加一个可选的案例名称过滤器，移除过滤器后与旧驱动逐字一致，没有改案例主体、源代码修订、依赖、合同或分组。

- aggregate：一次构建后，五项公开案例在同一子进程执行，整组上限 20 秒。
- isolated：一次构建后，每项公开案例在新子进程执行，单项上限 3 秒，整组共享 20 秒上限。超时杀死子进程并等待退出，返回对应案例名和 `case-timeout`，继续下一项。
- 整组额度耗尽的未执行项明确记为 `split-time-budget-exhausted`，不计入实际行为反馈。外层模型任务取消继续向上传播，不伪造为一组案例失败。
- 输出必须是所请求案例的一条合法结果；错误名称、缺失/多余结果或坏 JSON 不能变成通过。

两组最终验收统一配置为 isolated，避免各自使用不同评分器。新增机制包含进程状态隔离、逐案例较短时限和结果粒度变化，不能将影响全部归结为“多返回一些文字”。整组预算没有增加，但每项案例的容许时间与跨案例状态共享方式不同。

原 Skill、current reminder、现有语法/原子编辑工具、工具声明与 schema、Flash / Anthropic / disabled、8192 输出上限均固定。单次仍为 180 秒、12 请求/轮、独立 build 最多两次、公开验证最多两次；逐案例执行不重复构建。没有启用编译预检。

四次顺序在模型调用前冻结：第一轮 aggregate→isolated，第二轮 isolated→aggregate，每次全新工作区。采用规则也预先冻结：全部四次可评分，isolated 获得行为反馈的尝试更多，至少一对整题改善且没有退化。固定次数结束后不追加样本。

新目录与新报告单列，旧基线分数、原目录和原驱动未回写。只有一个已消费开发任务，不能推断跨任务泛化或 Skill 改善。

## 校准

历史修复前/后分别在 aggregate 与 isolated 的 public/acceptance 下核查，共八项控制：修复前的失败名单完全相同，修复后均 12/12。另四项检查覆盖：

1. 在历史修复版中注入一个明确标注的挂起故障；isolated 返回五条具名结果，挂起的第四项为超时，第五项仍通过。
2. 同一个故障在 aggregate 下复现整组 `process-timeout`，丢失逐案例结果。
3. 保留 split 在 provider 调用前拒绝。
4. 外层取消向上传播，避免伪造评分。

校准 12/12 在模型运行前完成；合成故障不计入真实修复成绩。构建零警告/错误，工具/边界检查 53/53、工作流检查 14/14、自检 47/47，独立保留 split 拒绝 3/3。分析器负向检查 9/9。

## 真实运行

| 轮次 | 条件 | 请求 | 模型阶段秒数 | 获得公开行为结果 | 终态 |
|---|---|---:|---:|---|---|
| 1 | aggregate | 12 | 75.19 | 有，编辑版本 4/5；后一次构建失败 | 轮次耗尽未提交，未评分 |
| 1 | isolated | 12 | 65.04 | 无，两次验证停在构建 | 提交后编译失败 CS0100 |
| 2 | isolated | 12 | 66.31 | 无，两次验证停在构建 | 提交后编译失败 CS0029 |
| 2 | aggregate | 12 | 119.51 | 有，初始未改版本 4/5 | 轮次耗尽未提交，未评分 |

| 指标 | aggregate 两次 | isolated 两次 |
|---|---:|---:|
| 可评分 | 0 | 2 |
| 未评分 | 2 | 0 |
| 整题通过 | 0 | 0 |
| 获得公开行为结果 | 2 | 0 |
| 模型请求 | 24 | 24 |
| 模型阶段秒数合计 | 194.70 | 131.35 |

隔离组两次均未进入公开案例执行，因此新增机制在这两个真实样本中尚未发挥作用。不能用这张小样本表宣称隔离造成编译失败，也不能用较短耗时宣称效率提升。整组第二轮的反馈来自未修改代码，不代表修复进展。

两次 aggregate 的原生终态均为 `ToolRoundLimitReached`、Failure=null，第一轮末次调用 read_file，第二轮末次调用 apply_edits，均没有接受提交。它们不是 180 秒超时或 provider 故障，没有由宿主补交，也没有对工作文件事后评分。宿主汇总的 `infrastructure-failed` 在本报告中明确细分为“轮次耗尽未提交”。

隔离组原始评分均 0/2，表示 public/acceptance 各一条 build 失败，不能解读为执行了两条行为案例。CS0100 为重复参数名；CS0029 为类型转换错误。没有完整可评分配对，所以不能从“零可比较配对”推断零退化或等效。

## 审计与决定

48 次模型请求均 HTTP 200 且有终止信号；实际发送 disabled 与 8192 上限，未观察到 thinking 事件。原 Skill 的实际加载、同题初始请求、全部工具声明、每轮动态 reminder、提交回执与封存源码/驱动均核对通过。模型侧编译与验证额度仍受原上限约束。

29 份冻结实验代码与当前文件哈希一致。两组实际 profile 都是 current reminder、syntax-only；共享执行器额外导出的 compile-first-policy 文件/哈希没有启用，不能据该遗留工件误判实验条件。默认路径仍为 aggregate，新增隔离行为须显式选择。

请求未检出保留题特有标识，文本工件未检出凭据模式；属于有限工件审计，不是完整的信息隔离证明。SDK、版本/API 基线和无关 WIP 未在本轮修改；没有提交、推送或发布。

决定：不采用为默认机制，不生成候选或继续扩大本批样本。当前更直接的阻塞仍是编译诊断修复不完整与末轮未提交，应分开研究，不能靠追加本轮次数获得采用证据。

证据：冻结方案 (`../../artifacts/evolution/20261209-023453-gate-feedback-e7a166ca/feedback-plan.json`)、实验 manifest (`../../artifacts/evolution/20261209-023453-gate-feedback-e7a166ca/manifest.json`)、原始结果 (`../../artifacts/evolution/20261209-023453-gate-feedback-e7a166ca/report.json`)、完整分析 (`../../artifacts/evolution/20261209-023453-gate-feedback-e7a166ca/baseline-analysis.json`)、校准 (`../../artifacts/evolution/20261209-023419-gate-feedback-check-481b816d/checks.json`)、边界审计 (`../../artifacts/evolution/20261209-023453-gate-feedback-e7a166ca/boundary-audit.json`)、决定 (`../../artifacts/evolution/20261209-023453-gate-feedback-e7a166ca/decision.json`)。

```bash
# 复核已保存结果，不调用模型。
python3 spike/Dougong.Evolution.Experiment/corpus-gates-feedback/analyze.py artifacts/evolution/20261209-023453-gate-feedback-e7a166ca
python3 spike/Dougong.Evolution.Experiment/corpus-gates-feedback/check_analysis.py artifacts/evolution/20261209-023453-gate-feedback-e7a166ca
```
