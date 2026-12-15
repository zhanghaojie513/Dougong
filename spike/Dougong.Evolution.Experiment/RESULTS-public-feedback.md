# 公开反馈工具与最终留出验证

2026-12-04。**公开行为验收已接入真实 Agent，并观察到“构建成功但执行失败 → 模型修改代码 → 公开样例通过 → 宿主留出验收通过”的完整轨迹。原版和候选在当前配置下均为 6/6，没有观察到候选 Skill 的额外成功率收益，保留原版、不激活候选。**

这是任务内反馈与修复机制的验证，不等于自动改写 Harness 或 Skill 已产生跨任务收益，也不是完整的生产级自我进化系统。

## 本轮改动

- 新增实验侧 `verify_examples` 工具，通过正常 `ToolDispatcher` 执行。工具只构建当前程序、运行固定的三个 development 样例，返回真实退出码、诊断、实际 JSON 和期望值。
- 无 split、路径、命令等可选参数；模型不能请求 validation 或 holdout 数据。
- 每任务最多两次公开验收。通过记录绑定精确源码哈希，后续修改代码不会继续算作已验证。
- 原版和候选同时添加相同工具和完成前验收指令。该组合是新的 Harness 配置，未修改两份 Skill 原文。
- 报告新增反馈配置、调用次数及最终源码验收状态；比较器拒绝混合不同反馈配置。
- 仍由宿主在模型执行结束后独立构建并验收当前 split；工具本身只运行 development 样例。

源码入口：[PublicExamplesTool.cs](PublicExamplesTool.cs)、[PublicExamplesChecks.cs](PublicExamplesChecks.cs)、[Program.cs](Program.cs)。本轮未修改 SDK 公共 API、版本号或 API 基线。

## 固定条件

| 项目 | 条件 |
|---|---|
| 模型 | mimo-v2.6-flash |
| 思考配置 | disabled，检查实际发送字段及返回事件 |
| 反馈配置 | public-examples |
| 执行模式 | discovery，模型选择是否加载技能 |
| 预算 | 每任务 180 秒、8 个工具轮次；公开验收最多 2 次 |
| 重复次数 | 每个任务、每个版本各 1 次 |
| 原版 Skill | `45777FCF5996A6FD1E0DD1E4EE51F4EE7999A88BA363BBD9B113127D043F78D6` |
| 固定候选 Skill | `DB6B46AB41FB0D3ED2AD425BAEF451DD8D877D18E3AC5A1A026D7A6C2BDB401F` |
| 执行器/配置 | `7BE693301ABE934D618E1F0D2685AF40B8D1F60EC7839DFA0F4385D1BBA42576` |
| 任务集合 | `308C333F38D7F1646949C9B0D6E26628A11C61F761B4EDA4DF7B9E02F9DBB95E` |

使用独立程序集快照固定执行器，各组串行执行；development 原版先跑，validation 候选先跑，最终 holdout 原版先跑。没有随机化或统计显著性分析。

候选从此前 development 证据生成，本轮没有再次生成、编辑或按 validation / holdout 结果调参。validation 通过后，配置与候选保持不变，最终 holdout 对每个版本仅执行一次。

## 结果

| 数据集合 | 原版 | 候选 | 解释 |
|---|---|---|---|
| development | 2/2 | 2/2 | 样例已用于公开反馈，属于训练表现 |
| validation | 2/2 | 2/2 | 输入与期望值未提供给模型 |
| holdout | 2/2 | 2/2 | 冻结候选与配置后的最终检查 |

12 次任务执行均正常结束、均实际加载 Skill，最终源码均有精确匹配的公开验收通过记录。三组配对均为 0 项改善、0 项回归。

| 执行统计 | 原版 | 候选 |
|---|---:|---:|
| 模型调用 | 31 | 34 |
| 已报告 tokens | 43288 | 96088 |
| 整次缺报调用 | 0 | 0 |
| 公开验收执行 | 6 | 7 |
| 最终源码公开验收有效 | 6/6 | 6/6 |

全部 65 次 HTTP 请求均实际发送 disabled，返回的思考增量计数为 0，均观察到终止信号。本轮未出现预算或流解析中断。token 数不换算账单金额；候选本轮已报告用量更高，不能宣称效率改善。

与此前 build-only 的结果不合并比较：工具与完成要求都变了，执行器哈希也不同。当前样本只是同一 CSV 程序的少量边界任务，不能推出真实业务成功率或将结果单独归因于工具、指令或 Skill。

## 真实失败后的修复轨迹

候选执行 whitespace-unicode 任务时，首次公开验收的构建退出码为 0，但三个公开样例都因把表头 `quantity` 当作数字而异常退出。工具把 `FormatException` 和样例输入/期望值返回给模型。

之后的事件顺序为：

1. `verify_examples` 返回失败，源码哈希 `BE9DAAA4C7EF58479D61676D3C0F50916DA07F7432A841853D337322761E1811`。
2. 模型经 `write_program` 修改程序。
3. 再次 `verify_examples`，三个公开样例全部通过，源码哈希变为 `8EFCD7DDF46BC4EB697927D0B48B3FC3575F62E77F5DE0486879CB86AA9B72E2`。
4. 模型执行结束后，宿主对最终源码执行独立的留出验收，通过；最终源码哈希与第二次公开验收一致。

这次任务属于 holdout 集合，但模型收到的两次验收反馈始终只来自固定 development 样例。留出数据及其结果没有在任务过程中返回给模型；隐藏验收在 Agent 结束后才执行。

抽取的修复证据 (`../../artifacts/evolution/20261204-055934-candidate-d75ddcc4/public-repair-evidence.json`) · 完整事件 (`../../artifacts/evolution/20261204-055934-candidate-d75ddcc4/whitespace-unicode-1/events.jsonl`) · 最终源码 (`../../artifacts/evolution/20261204-055934-candidate-d75ddcc4/whitespace-unicode-1/workspace/Program.cs`)

## 原始报告

| 集合 | 原版 | 候选 | 配对比较 |
|---|---|---|---|
| development | 报告 (`../../artifacts/evolution/20261204-055202-baseline-daeeed6c/report.json`) | 报告 (`../../artifacts/evolution/20261204-055258-candidate-4b3dbb80/report.json`) | 比较 (`../../artifacts/evolution/20261204-055258-candidate-4b3dbb80/comparison.json`) |
| validation | 报告 (`../../artifacts/evolution/20261204-055610-baseline-ba97eeee/report.json`) | 报告 (`../../artifacts/evolution/20261204-055453-candidate-a1b8a765/report.json`) | 比较 (`../../artifacts/evolution/20261204-055453-candidate-a1b8a765/comparison.json`) |
| holdout | 报告 (`../../artifacts/evolution/20261204-055806-baseline-1eb9dce7/report.json`) | 报告 (`../../artifacts/evolution/20261204-055934-candidate-d75ddcc4/report.json`) | 比较 (`../../artifacts/evolution/20261204-055934-candidate-d75ddcc4/comparison.json`) |

原始数据位于 Git 忽略的本地 `artifacts/`，摘要和源码说明可随仓库保存。

## 检查与后续边界

- 实验工程构建：0 警告、0 错误。
- 自检 37/37：包括真实正确/缺陷程序执行、工具经 dispatcher 调用、隐藏 split 拒绝、源码修改后旧通过失效、两次预算、可操作的失败诊断，以及传输检查。记录 (`../../artifacts/evolution/20261204-055127-self-check-139ad229/checks.json`)
- 比较器检查 14/14：包括思考配置和反馈配置不一致拒绝、缺失/重复任务拒绝，以及全通过时不强行生成候选。记录 (`../../artifacts/evolution/comparison-controls-j090rlnf/checks.json`)

**决定：保留原版 Skill；保留可选的公开反馈工具作为宿主集成示例，不自动激活候选。**公开反馈机制已通过真实链路验证，自动改写 Skill 的额外价值仍未证实。

当前最终留出集已被查看。下一轮若修改技能、工具或策略，应准备新的最终留出任务。后续优先接入真实项目的失败任务及领域验收器，再据第二个任务族的接入经验决定哪些契约值得进入 SDK；首期 B 的版本激活层仍未实施。
