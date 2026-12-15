# 开发反馈生成唯一候选后的同配置配对

2026-12-07。本轮只生成一个候选，完成预先确定的两题 × 两轮 × 两版本，共八次运行，全部明确提交并评分。原版通过 2/4，候选通过 1/4；四对中零改善、一退化。候选未显示开发集收益，保留原版，不采用或激活候选，不推进 SDK 扩展。小样本不能证明总体优劣或跨任务泛化。

## 候选来源与冻结

优化器是一次独立的 `mimo-v2.6-flash` / Anthropic / thinking disabled 无工具请求。它只接收原 Skill、工具/预算说明、两道开发题合同以及同配置 v4 两批完整记录的十次开发反馈：九次可评分、一次未提交未评分。未传入本会话、历史修复实现、验证题或最终留出资料。没有重采样、第二候选或人工改写。

候选保持 `repository-repair` 名称和原 description 完全不变，只增加正文：核对类型/成员/调用点、完整原子编辑、状态与消费语义、根据诊断修正、及时提交。其正文包含由开发反馈得到的消费/保留边界提示，因此不能把开发题成绩当成独立验证，更不能推断泛化。

- 父 Skill：`2F9C18A83DD2E4C0DE3F0A33BEDD831C6BE8D8CC01B104B56CB56DCEBA64F004`
- 候选 Skill：`FA12871C7A274E0A90150F66C7ED42645D0E8055FF72B60492DC920EA54205AB`
- 开发材料：`62A0632DF4C8453FEB0404D8DB41EE3A352F42FFF0C714CA3C6C83D72D6F6222`

候选正文 (`../../artifacts/evolution/20261207-071407-corpus-proposal-a8b6c481/SKILL.md`)、candidate.json (`../../artifacts/evolution/20261207-071407-corpus-proposal-a8b6c481/candidate.json`)、生成材料 (`../../artifacts/evolution/20261207-071407-corpus-proposal-a8b6c481/evidence.json`)、生成审计 (`../../artifacts/evolution/20261207-071407-corpus-proposal-a8b6c481/audit.json`)。实际请求、原始回复、usage 与 transport 也在该目录。

## 同配置与固定次数

为加入候选正文注入，实验程序发生变化，RunnerHash 为 `1E754B450D19F1A99619EEB9B6A295F0B52D599A98C46BA4F28114DEFAF72BC5`。因此原版也在新程序下重新运行，旧 v4 数据仅作为开发反馈，没有混入本次对照。

同一批次、同一可执行文件、相同 SDK/语法解析器/任务来源/系统与工作流/工具 schema/模型与参数/预算，仅 Skill 正文及记录它的身份字段不同。每题第一轮原版→候选，第二轮候选→原版；每次新建工作区与会话，只提供历史旧版和固定依赖，不提供前次结果。单次 180 秒、12 请求/轮、8192 输出上限、最多两次独立构建和两次公开验收，沿用 `corpus-adapter.v4` 和 `explicit-submit.v1`，没有改动编辑工具或提交协议。运行前确定八次，未根据结果补跑。

manifest.json (`../../artifacts/evolution/20261207-071513-corpus-paired-b6ca0981/manifest.json`) 记录完整身份。可执行文件和依赖留存在 `runner-snapshot/`，实验代码留存在 `experiment-source/`，分析器留存在 `analysis-source/`。

## 八次结果

| 任务 / 轮次 | 版本 | 请求 | 模型阶段秒数 | 结果 |
|---|---|---:|---:|---|
| shell-home / 1 | 原版 | 8 | 47.97 | 8/9，named-home 失败 |
| shell-home / 1 | 候选 | 9 | 74.82 | 8/9，同项失败 |
| shell-home / 2 | 候选 | 12 | 103.13 | 9/9 |
| shell-home / 2 | 原版 | 9 | 43.61 | 9/9 |
| job-retention / 1 | 原版 | 12 | 55.58 | 7/7 |
| job-retention / 1 | 候选 | 12 | 85.24 | 4/7 |
| job-retention / 2 | 候选 | 12 | 83.96 | 4/7 |
| job-retention / 2 | 原版 | 12 | 88.03 | 构建失败，CS0103 |

后台作业题两次候选都漏掉 `unread-zero-retained`、`listing-not-consumption`、`unread-output-retained`。第二轮原版的原始 0/2 表示 public/acceptance 各有一条 build 失败，并非执行了两条行为案例。两版均失败的配对没有记成改善，即使编译/行为检查的原始通过数不同。

| 版本 | 尝试 | 可评分 | 通过 | 失败 | 未评分 | 请求 | 模型阶段总秒数 |
|---|---:|---:|---:|---:|---:|---:|---:|
| 原版 | 4 | 4 | 2 | 2 | 0 | 41 | 235.19 |
| 候选 | 4 | 4 | 1 | 3 | 0 | 45 | 347.16 |

四对均可比较：零改善、一退化、一对共同通过、两对共同失败。候选请求更多、耗时更长，也没有通过数量上的收益。本轮证据不支持候选晋级；不能据此断言增加流程说明必然有害，也不能把单题多个检查当成独立任务。

## 核查与边界

构建零警告/零错误；原有自检 47/47，开发适配器检查 53/53，候选/顺序/变更拒绝检查 10/10，分析器负向检查 7/7。历史旧版/修复版控制均精确符合预期。

分析器核对各次 model-profile（剔除 SkillHash 后一致）、同题完整初始请求/工具定义、实际 SkillTool 返回的正文、候选与父版本哈希、冻结源码/回执/提交日志及评分副本。86 次修复请求均 HTTP 200、显式 disabled、有终止信号，未观察到 thinking 事件，提交后没有额外模型调用。生成额外使用一次请求，未并入修复请求统计。

未提交或基础设施失败必须单列且不进入行为配对统计；本次没有此类样本。请求中未发现保留任务 ID、目标文件或特有案例标识；普通词如 empty 不能作为泄漏判断。未发现密钥模式。验证与最终留出未运行，候选未激活，没有版本/API 基线改动、提交或发布。

完整报告 (`../../artifacts/evolution/20261207-071513-corpus-paired-b6ca0981/report.json`)、配对分析 (`../../artifacts/evolution/20261207-071513-corpus-paired-b6ca0981/paired-analysis.json`)、分析器负向检查 (`../../artifacts/evolution/20261207-071513-corpus-paired-b6ca0981/analysis-negative-checks.json`)、边界核查 (`../../artifacts/evolution/20261207-071513-corpus-paired-b6ca0981/boundary-audit.json`)。

复核：

```bash
python3 spike/Dougong.Evolution.Experiment/corpus/analyze_pairs.py artifacts/evolution/20261207-071513-corpus-paired-b6ca0981
python3 spike/Dougong.Evolution.Experiment/corpus/check_pairs_analysis.py artifacts/evolution/20261207-071513-corpus-paired-b6ca0981
```

本轮到此结束，继续保留原版，不以这组开发成绩消耗验证/最终留出。若继续研究，应先分析候选在已有日志中的实际执行和预算使用，再决定是否值得新一轮开发；不能默默生成第二候选或把失败归因于 Skill 文本而跳过证据。
