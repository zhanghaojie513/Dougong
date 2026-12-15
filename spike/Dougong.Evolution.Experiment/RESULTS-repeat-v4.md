# 固定 v4 配置的独立重复

2026-12-07。按运行前确定的次数，对两道开发题各追加三次独立运行，共六次。五次明确提交并评分，一次耗尽轮次未提交；没有选择性重试或修改配置。后台作业题新三次均失败，合并同配置已有两次为四败一过，取得任务级反复失败信号；具体验收项/编译诊断各不相同，尚无单一错误模式重复或统计显著性结论。

## 配置与检查

本组直接使用已有二进制，未重建或修改 C# 代码、Skill、工具、提交协议、语法检查、系统/工作流提示、预算及任务。五个程序集（Runner、Agent、Ai、Roslyn CSharp/Core）、catalog 和模型 profile 与 v4 参考组一致。同题初始请求的完整规范化哈希也一致，包括消息、工具 schema、输出参数与附加选项。批次次数从每题两次变为三次，不改变单次输入/工具/预算。

所有运行均从同一历史旧版和新会话开始，不读取前次结果。模型仍为 Flash / Anthropic / thinking disabled，单次 180 秒、12 请求、两次构建、两次公开验收。53/53 适配器检查和历史旧版/修复版对照通过。整个批次按计划完成；没有补跑未提交样本。

## 六次新结果

| 任务 / 重复 | 请求 | 模型阶段秒数 | 终态 | 最终结果 |
|---|---:|---:|---|---|
| shell-home / 1 | 9 | 64.88 | Submitted | 8/9 |
| shell-home / 2 | 12 | 99.71 | ToolRoundLimitReached | 未评分 |
| shell-home / 3 | 9 | 41.23 | Submitted | 9/9 |
| job-retention / 1 | 12 | 85.96 | Submitted | 构建失败 |
| job-retention / 2 | 11 | 55.00 | Submitted | 5/7 |
| job-retention / 3 | 12 | 117.61 | Submitted | 构建失败 |

未提交的 shell-home / 2 没有执行最终验收，不计为行为失败。两次构建失败的原始报告各有 public/acceptance 的 build 检查失败（0/2），不代表运行了两条行为案例。

开发反馈显示：shell-home / 1 漏掉 named-home；job-retention / 1 为 CS0266 类型转换错误；job-retention / 2 未保留零输出未读作业且把列举当成消费；job-retention / 3 为 CS1061/CS7036，涉及成员及方法参数不匹配。这些仅来自开发题，未读取或运行其他任务的模型评分。

## 与已有 v4 合并观察

| 任务 | 尝试 | 可评分 | 通过 | 失败 | 未评分 |
|---|---:|---:|---:|---:|---:|
| shell-home | 5 | 4 | 2 | 2 | 1 |
| job-retention | 5 | 5 | 1 | 4 | 0 |
| 合计 | 10 | 9 | 3 | 6 | 1 |

已有四次是上一阶段完整保留的预定基线，新六次是事先确定的新批次；没有只挑失败样本合并。不能把这张小表用于估算更广泛的成功率。每题内具体失败案例或编译诊断都只出现一次：任务级失败能够再次观察到，但不能把它概括为一个已稳定定位的 Skill 缺陷，更不能把观察到失败解释成 Skill 已有改善。

判断：开发集已提供足够的**探索性候选改写反馈**。下一步可只用开发资料提出一个通用候选，重点约束类型/调用点一致性和状态不变量核对，再在相同配置下配对比较原版与候选。候选效果仍必须由对照证明；本轮不改写、加载或激活候选，不提前使用验证与最终留出。

## 可核查证据

- 新批次：manifest.json (`../../artifacts/evolution/20261207-065455-corpus-baseline-c4cebcfb/manifest.json`)、report.json (`../../artifacts/evolution/20261207-065455-corpus-baseline-c4cebcfb/report.json`)、diagnostics.json (`../../artifacts/evolution/20261207-065455-corpus-baseline-c4cebcfb/diagnostics.json`)。
- 本批分析：20261207-v4-new-repeat-analysis.json (`../../artifacts/evolution/20261207-v4-new-repeat-analysis.json`)。合并分析：20261207-v4-pooled-repeat-analysis.json (`../../artifacts/evolution/20261207-v4-pooled-repeat-analysis.json`)。
- [analyze_repeats.py](corpus/analyze_repeats.py) 只读取完整记录，验证配置/初始输入一致后，按任务汇总评分、未评分及诊断/案例重复；不调用模型。未评分样本不进入失败模式统计。脚本已在两份完整批次上实际运行。

五份提交的回执、冻结副本和验收文件哈希一致，提交后没有额外模型调用；未提交样本没有最终验收目录。65 次 HTTP 请求均为 200、显式 disabled、有终止信号，未观察到 thinking 事件。验证/最终留出任务 ID 和 acceptance 案例名称未进入模型请求，未保存模型密钥。完整运行程序集及依赖保存在新组 runner-snapshot。
