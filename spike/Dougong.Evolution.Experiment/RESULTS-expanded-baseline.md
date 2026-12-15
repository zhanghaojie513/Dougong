# 扩展真实任务后的原版基线

2026-12-08。新增六个真实历史缺陷并固定四开发/两保留评测划分，完成四道新开发题各两次原版运行。正式八次全部明确提交并评分：六次通过、一次行为失败、一次编译失败，没有未提交或基础设施失败。失败集中于跨会话工作区锁题，但具体失败项不重复，尚不能归因为一个稳定 Skill 缺陷。

本轮只建立基线，没有生成第三候选、比较候选或激活 Skill。两个新评测题没有调用模型，原最终留出仍封存。此前已使用的验证题未作为新样本。

## 新任务和划分

| 任务 | 历史修复 | 划分 | 原版基线两次 |
|---|---|---|---|
| manifest-snapshot：插件清单集合快照 | c65f5f6 | development | 通过、通过 |
| workspace-gates：跨会话共享互斥及路径规范化 | e0cc01d | development | 行为失败、编译失败 |
| resource-base：按会话目录构造文件资源键 | 5c7a2da | development | 通过、通过 |
| terminal-margin：避免写满终端最右列 | 69ff4ee | development | 通过、通过 |
| plan-readonly：计划阶段漏放行只读工具 | 39c097e | 新保留 validation | 未运行模型 |
| stream-sentinels：空字符串流式哨兵 | 139cead | 新保留 validation | 未运行模型 |

六个提交、六个不同目标文件，均为完整真实历史文件；依赖也是历史原文件，并核对在修复提交前后逐字不变，没有替换产品逻辑的桩。流式题来自仓库实际使用的 Comparison 连接器，不将它称为生产 SDK 实现。两个文件协调题是同一 family，统一放在开发划分，避免相近能力跨划分。

这是一组为单目标文件 fixture 筛选的小型仓库任务，不是广泛业务的随机样本；六个目标也不等于六个统计独立组件。任务均来自同一仓库演进，少量基础契约源文件共享，不能宣称无关联。行为驱动检查有限，不代表完整兼容性或真机终端验证。

[冻结 catalog](corpus-next/catalog.json)、[来源与驱动说明](corpus-next/README.md)、[冻结信息](corpus-next/freeze.json)。最终 catalog SHA-256 为 `04EF70826E743F7CC80A5F3E7FFFA1E180BAF77A7DA05388BE02B581462C90B6`。原 catalog 文件保持不变。

## 校准修正与排除批次

本轮有一次明确排除的校准模型批次，不能只展示重跑后的成绩。

首次宿主校准的 terminal-clear fixture 缺少 Output 依赖，且该依赖本身在修复提交中变化，无法满足支持代码保持不变的约束。它在任何模型调用前被排除，改用同属终端呈现的末列折行缺陷，未移动划分。原失败记录和驱动保留。

第一次模型批次在三个结果完成后中止：静态复核发现 resource-base 合同未写明测试依赖的新增公开接口名称，terminal 驱动也可避免依赖私有构造函数。这两个受影响的任务当时均尚未进入模型请求，没有使用它们的模型结果调整合同或选题。修正只涉及明确公开 API 名称和改走公开创建接口，没有改变任务/划分/版本/行为期望/Skill/单次预算。

该批三次已完成、第四次进行中取消，共 29 条请求记录，全部单列保留，不纳入正式八次，也不用于 Skill 改写或推断收益。修正后固定 fixture revision 2，重新跑全部历史控制，重新冻结并从新会话启动正式八次。不能把两批成绩差异当成模型或 Skill 改善。

排除证据：excluded-calibration.json (`../../artifacts/evolution/20261208-083524-expanded-baseline-f4ad0cf2/excluded-calibration.json`)、请求/样本计数 (`../../artifacts/evolution/20261208-083524-expanded-baseline-f4ad0cf2/calibration-accounting.json`)。正式组 69 条、排除组 29 条，共记录 98 条模型请求；取消请求的完整用量未必可得，不据此估算计费。

## 正式运行配置和结果

仍用原始 Skill `2F9C18A83DD2E4C0DE3F0A33BEDD831C6BE8D8CC01B104B56CB56DCEBA64F004`，Flash / Anthropic / thinking disabled、180 秒、12 请求/轮、8192 输出上限、最多两次独立构建/两次公开验收，沿用原子编辑、语法保护、独立提交和宿主重建评分。

为接入独立的新任务集，实验程序增加选择入口和 catalog 哈希固定检查，RunnerHash 为 `BD2CA0443DF5BD96D1FC3EDB0FE0826B4243621D8B68C8E7D5647CBFC79B703F`。SDK、解析器、静态提示/工作流、工具和单次预算与此前保持一致。外层批次截止为 40 分钟，仅容纳固定八次最多各 180 秒及控制/构建，不增加单次预算。本组不与旧任务或其他程序哈希样本混算。

| 任务 / 重复 | 请求 | 模型阶段秒数 | 结果 |
|---|---:|---:|---|
| manifest-snapshot / 1 | 7 | 19.27 | 7/7 |
| manifest-snapshot / 2 | 6 | 16.07 | 7/7 |
| workspace-gates / 1 | 11 | 72.89 | 6/8，行为失败 |
| workspace-gates / 2 | 12 | 63.85 | 构建失败，CS9113 |
| resource-base / 1 | 9 | 36.67 | 7/7 |
| resource-base / 2 | 11 | 93.96 | 7/7 |
| terminal-margin / 1 | 7 | 16.53 | 7/7 |
| terminal-margin / 2 | 6 | 14.51 | 7/7 |

正式组共 69 次请求，模型阶段总时长约 333.74 秒。八次可评分、六次通过、两次失败、零未评分；不把原始检查通过比例当作整体成功率。workspace-gates 第二次的原始 0/2 是 public/acceptance 各一条 build 检查失败，未执行两条行为案例。

## 失败类别和执行观察

跨会话锁题第一轮漏掉 `normalized-cross-instance` 和 `same-instance-path-alias`，说明最终修改仍未正确处理等价路径。第二轮因 CS9113 未读取参数导致构建失败；fixture 开启 warnings-as-errors，因此这项编译诊断阻止验收。两次都属于明确提交的失败，不是基础设施失败或未提交。

同一道任务两次失败，但没有同一最终编译诊断或同一行为检查项重复。只能说存在任务级反复失败信号，不能声称已定位统一 Skill 根因。

两轮锁题各调用两次 verify_examples，均停在编译阶段，没有获得行为案例反馈。第一轮最终哈希没有公开验收记录；第二轮最终哈希其实已在第 7 请求验证并报 CS9113，后续改动又回到这一已知失败状态后提交。此前将两轮概括为“最终哈希都没验证”不准确，已根据哈希回放更正。第一轮最后修到可编译，但仍留下路径语义问题；第二轮最终仍编译失败。这个执行模式值得后续单独诊断，但还不能证明增加预算、改变工具或改 Skill 就会改善。

正式组共观察到三次工具拒绝：锁题一次语法拒写，文件资源题一次参数/schema 拒绝及一次语法拒写。文件资源题最终通过，说明出现工具错误不等于最终行为失败，也不能将所有失败归因于工具。没有预算耗尽未提交、provider 或运行时基础设施失败；调用到第 12 请求后正常提交不算预算耗尽未提交。

下一步优先只读分析锁题的编译返工和反馈额度使用，再决定是否需要单独的工具/工作流对照或进一步开发样本。若改工具/预算，应作为独立实验，保留原 Skill 和原配置对照；本轮不把这个假设包装成 Skill 改善证据，不立即生成第三候选。

## 核查与封存边界

六题两次已知历史控制共 48 组全部满足预期，修复版共 86/86，旧版 38/86：控制报告 (`../../artifacts/evolution/20261208-083924-expanded-controls-57fca55c/report.json`)。这些包括新保留题的宿主历史控制，没有模型评分，不等于消费了它们的模型评测。

构建零警告/零错误；原有自检 47/47，固定新集合/原版/次数/拒绝保留题检查 6/6，正式运行内适配器检查 53/53，分析器负向检查 9/9。fixture 修正后重新构建和检查了新哈希选择；47 项自检来自同一轮选择代码、修正 catalog 哈希常量前的构建，不将其宣称为哈希修正后额外复跑。

各次 model-profile 相同，同题初始消息/工具 schema 相同，实际加载原版正文；请求和响应/usage 数量一致。原版 Skill、完整任务集、五个程序集、提交源码和回执、宿主重建源码/驱动均核对，提交后没有额外模型调用。69 次正式请求均 HTTP 200、显式 disabled、有终止信号，未观察到 thinking 事件。

请求未出现新保留题及原最终留出的任务/目标文件/特有案例标识，文本日志/文档未检出密钥模式。这只是有限标识和模式检查，不代表通用泄漏证明或 OS 沙箱。新评测题模型调用为零，原最终留出模型调用为零；未激活、改版本/API 基线、提交或发布，未改无关 SDK WIP。

正式证据：manifest (`../../artifacts/evolution/20261208-084242-expanded-baseline-75f59d2d/manifest.json`)、固定方案 (`../../artifacts/evolution/20261208-084242-expanded-baseline-75f59d2d/baseline-plan.json`)、原始报告 (`../../artifacts/evolution/20261208-084242-expanded-baseline-75f59d2d/report.json`)、分类/步骤分析 (`../../artifacts/evolution/20261208-084242-expanded-baseline-75f59d2d/baseline-analysis.json`)、边界核查 (`../../artifacts/evolution/20261208-084242-expanded-baseline-75f59d2d/boundary-audit.json`)、负向检查 (`../../artifacts/evolution/20261208-084242-expanded-baseline-75f59d2d/analysis-negative-checks.json`)、决定 (`../../artifacts/evolution/20261208-084242-expanded-baseline-75f59d2d/decision.json`)。程序、实验源文件和分析器均保存快照。

```bash
python3 spike/Dougong.Evolution.Experiment/corpus-next/analyze_baseline.py artifacts/evolution/20261208-084242-expanded-baseline-75f59d2d
python3 spike/Dougong.Evolution.Experiment/corpus-next/check_analysis.py artifacts/evolution/20261208-084242-expanded-baseline-75f59d2d
```
