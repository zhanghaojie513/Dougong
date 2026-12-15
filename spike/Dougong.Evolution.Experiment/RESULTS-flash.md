# Flash 后续实验：候选有开发集信号，暂不晋级

2026-12-04。按用户要求，本轮全部真实模型调用使用 `mimo-v2.6-flash`，包括原版基线、候选生成和候选评测。**已跑通有效失败 → 生成候选 → 对照评测 → 保留原版的实验路径；候选未满足晋级条件，没有激活。**

Pro 的首次记录保留在 [RESULTS.md](RESULTS.md)。本轮不与 Pro 做原版/候选效果对比。

## 条件与范围

- 每个开发任务重复两次，两种模式分开统计；原版与候选保持相同模型、任务集合和预算。
- 每次请求输出上限 8192 tokens；单任务模型执行上限 180 秒；其余约束见 [README](README.md)。
- 两组开发集均为 quoted-fields、money-rounding，每组共 4 次任务执行。候选只由 development 的原版证据生成。
- 执行器/程序集配置哈希一致：`FD36CEC885108E2A6D462C7C6455A1FC37468468D015D80D18F3ECD2B8C91E8F`。
- 任务集合哈希：`308C333F38D7F1646949C9B0D6E26628A11C61F761B4EDA4DF7B9E02F9DBB95E`。
- 独立命令曾并发运行；本轮不据耗时差异判断模式或技能优劣。没有随机化执行顺序，不作因果或显著性结论。

## 观察到的真实失败

原版诊断模式的 money-rounding 第 2 次执行：模型成功加载 Skill，构建成功，但宿主验收得到空 JSON 数组。

生成的解析器在遇到记录换行时提交了 records，却没有先把最后一个字段加入 fields。后面的 `if (f.Count < 4) continue` 把全部数据行跳过，构建无法发现这个错误。

同一编译产物独立执行两次，退出码都为 0、输出都为 `[]`，确认该产物的行为缺陷可复现。这不表示模型每次都会生成相同缺陷；其余重复执行有成功结果。

- 原版诊断报告 (`../../artifacts/evolution/20261204-013049-baseline-bd11ac53/report.json`)
- 失败源码 (`../../artifacts/evolution/20261204-013049-baseline-bd11ac53/money-rounding-2/workspace/Program.cs`)
- 两次独立复验记录 (`../../artifacts/evolution/20261204-013049-baseline-bd11ac53/money-rounding-2/reproduction.json`)

## 唯一候选

Flash 仅根据原版 development 报告、生成源码与公开合同生成一个候选，没有提供 validation / holdout 输入或期望值，没有人工改写模型输出。

[候选审阅副本](candidate-flash.SKILL.md)保留模型原文，不位于宿主默认技能发现根中，不会自动生效。它增加了字段/记录收尾检查、列数核对、避免静默跳过、金额与输出约束，以及如实说明验证范围等方法。

| 项目 | 值 |
|---|---|
| 父 Skill SHA-256 | `45777FCF5996A6FD1E0DD1E4EE51F4EE7999A88BA363BBD9B113127D043F78D6` |
| 候选 Skill SHA-256 | `DB6B46AB41FB0D3ED2AD425BAEF451DD8D877D18E3AC5A1A026D7A6C2BDB401F` |
| 生成调用 | 1 次 |
| 生成已报告 tokens | 11096 |

候选元数据 (`../../artifacts/evolution/20261204-013621-proposal-8065f802/candidate.json`) · 生成用量 (`../../artifacts/evolution/20261204-013621-proposal-8065f802/usage.json`)

## 开发集对照

| 模式 | 原版 | 候选 | 判断 |
|---|---|---|---|
| diagnostic | 3/4 通过，4 次均加载 Skill | 4/4 通过，4 次均加载 Skill | 同任务与重复编号配对：1 次改善、0 次回归；只有小样本初步信号 |
| discovery | 4/4 通过，4 次均加载 Skill | 首个任务加载后达到 180 秒上限，批次停止 | 候选报告不完整，不进入成功率比较，不将中断当成已完成的行为失败 |

诊断模式中，quoted-fields 原版和候选均为 2/2；money-rounding 原版为 1/2，候选为 2/2。

| 诊断模式任务执行用量 | 原版 | 候选 |
|---|---:|---:|
| 模型调用 | 21 | 20 |
| 已报告 tokens | 28292 | 58577 |
| 整次缺报调用 | 0 | 0 |

上述用量不含生成候选的 11096 tokens。token 数仅表示 SDK 收集的已报告用量，不推算缓存计费或账单金额。候选并没有证明成本改善。

证据：

- 原版正常发现报告 (`../../artifacts/evolution/20261204-013050-baseline-f14e8c5c/report.json`)
- 候选诊断报告 (`../../artifacts/evolution/20261204-013926-candidate-85f093be/report.json`)
- 正式比较器输出 (`../../artifacts/evolution/20261204-013926-candidate-85f093be/comparison.json`)
- 候选正常发现中断报告 (`../../artifacts/evolution/20261204-013927-candidate-5ef17fbc/report.json`)
- 比较器拒绝中断报告的记录 (`../../artifacts/evolution/20261204-013927-candidate-5ef17fbc/comparison-rejected.json`)

## validation 与预算中断

原版 diagnostic validation 首次批次：multiline 第 1 次通过，第 2 次达到 180 秒上限后停止。该不完整批次保留，不混入完整批次的统计。

随后另起一次相同配置、相同重复次数的完整批次：multiline 2/2、bom-and-crlf 2/2，合计 4/4，全部加载 Skill。

- 首次中断批次 (`../../artifacts/evolution/20261204-013622-baseline-9e9133e8/report.json`)
- 完整补跑批次 (`../../artifacts/evolution/20261204-014122-baseline-157d2238/report.json`)

原版和候选都曾出现模型调用时间预算中断，不能直接归因于候选 Skill。候选正常模式中断时，执行记录只有 Skill 加载和文件读取，尚未执行写入；源码仍是初始程序。没有证据将这次调用计为任务完成。

由于候选正常运行证据不完整，本轮没有继续消耗候选 validation 或最终 holdout；holdout 保持未用于真实模型评测。没有生成第二个候选，也没有根据 validation 结果调参。

## 检查与决策

- 实验工程重新构建：0 警告、0 错误。
- 使用本轮含有效失败的基线检查比较器：11/11 控制项通过。记录 (`../../artifacts/evolution/comparison-controls-ciz94f77/checks.json`)。该报告不满足“全通过”条件，因此脚本未执行无失败信号分支；该分支已有前轮验证记录。
- 实际不完整候选报告被比较器拒绝，返回码 2，未产生假成功率。
- 失败产物离线复验 2/2 一致。

本轮所有运行与生成合计记录到 166683 tokens，另有 2 次取消调用缺少用量；这不是完整账单消耗。该汇总包含无效/中断批次，避免只展示成功运行而隐藏资源投入。

**决定：保留原版；候选仅保留为可审阅产物，暂不晋级。**尚未验证候选泛化收益与正常模式的预算可靠性，不进入首期 B 的版本激活建设。

下一步先补足模型调用阶段的时间与流终态证据，区分服务延迟、思考/输出预算和任务循环问题；如需调整预算，应对原版和候选统一应用并记录新执行器版本。获得完整正常模式对照后，再决定是否进行候选 validation 和最后一次 holdout。

原始记录位于 Git 忽略的本地 `artifacts/`；本文保留摘要、哈希与定位路径，审阅副本可以随源码保存。
