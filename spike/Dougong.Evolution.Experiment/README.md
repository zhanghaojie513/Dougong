# Skill 改进实验：首期 A

最新：[batch-v7](RESULTS-real-harness-v7.md)有界只提交收尾在历史截断重放中，由真实模型1次调用、约2.215秒完成持久提交，原耗时加收尾296.697秒、总逻辑4次请求，代码未变。24历史+91工具控制通过；正式八次对照全部完成提交，但原版3/4、候选2/4，token比1.4536>1.25，故未晋级、保留题未用。交接证明不计作修复成功，旧批结果保持，v7不可补跑。

最新：[batch-v6](RESULTS-real-harness-v6.md)将失败依据和成功保护拆成独立观察引用，真实建议正确绑定3失败/5成功，候选已合规封存；24历史+81工具控制通过。新基线三题通过，锁题输出截断后原生Completed却无submit，SDK返回IncompleteEvaluation，未进行候选配对/保留验收/晋级，原版保持。`real-harness-v6-run`已有一次性claim，不得补跑；`real-harness-v6-check`不调用模型。

最新：[batch-v4](RESULTS-real-harness-v4.md)真实开发通过数2/4→3/4，八次交接完成，但token比1.2952超过1.25，未开启保留验收或晋级。唯一追加的[batch-v5](RESULTS-real-harness-v5.md)完成行为合同输入/负向格式/上下文去重修复及24+73控制检查，但建议误引成功题为失败来源，校验拒绝，0次任务执行。两批分别保留，不补跑替换；原版保持、保留题未用。

最新结构性执行约束实验见 [batch-v3](RESULTS-real-harness-v3.md)：保持原提示词，实际增加代码版本检查凭证、强制验证和提交门禁；八次真实尝试中，原版2通过2失败，候选2通过1失败1未完成，未晋级、保留题未用。`real-harness-v3-check`不调用模型，`real-harness-v3-run`已有一次性claim。候选锁题公开进程超时后未完成提交，该失败保持原样，没有补跑。

最新 Auto Harness 真实应用验收见 [batch-v1](RESULTS-real-harness.md) 与 [batch-v2](RESULTS-real-harness-v2.md)。v2 已通过一次真实调用生成并封存合规的 SystemPrompt 候选，完成八次同配置历史任务评测：原版3/4、候选2/4，质量退步，SDK拒绝晋级，保留题未用。新批次协议、响应、实际运行配置、提交及门槛审计均独立保存。`real-harness-v2-check` 不调用模型；`real-harness-v2-run` 已有一次性claim，不可补跑。本阶段是应用能力包闭环，下面保留早期 CSV/Skill 单题实验的范围与命令说明。

用 Dougong 的真实运行时和工具管线，观察一个 Skill 是否帮助模型修复 CSV 金额转换程序。该项目是仓库内实验，不发布 NuGet 包，不改变 SDK 公共 API，也不提供自动激活。

**当前范围：**一个任务族、一个 Skill、单候选、串行运行。合成案例只能提供初步信号，不能证明真实业务成功率或统计显著提升。最新的公开反馈、验证与留出结果见 [RESULTS-public-feedback.md](RESULTS-public-feedback.md)。历史记录：[Pro 首次结果](RESULTS.md)、[Flash 候选](RESULTS-flash.md)、[超时定位](RESULTS-timeout.md)。

## 多任务历史缺陷集

新增六个不同组件、不同修复提交的真实缺陷，开发/验证/最终留出各两题。多任务入口已接入。v1 开发基线一次通过 9/9、三次未完成；参数解码与批量编辑修正后的 v2 一次有效提交 8/9；v3 增加提交前语法检查；当前 v4 已完成两组共十次开发尝试（九次可评分，三次通过、六次失败、一次未评分）；后台作业题五次中四败一过，取得任务级反复失败信号，但没有单一错误模式重复或显著性结论。验证与最终留出尚未交给模型。原 SkillDiscovery 与 CSV 不计入新划分。任务与命令见 [corpus/README.md](corpus/README.md)，初始结果见 [RESULTS-corpus-development.md](RESULTS-corpus-development.md)，参数/批量编辑修正见 [RESULTS-infrastructure-v2.md](RESULTS-infrastructure-v2.md)，提交前语法检查见 [RESULTS-syntax-v3.md](RESULTS-syntax-v3.md)，显式提交协议见 [RESULTS-submit-v4.md](RESULTS-submit-v4.md)，最新固定配置重复见 [RESULTS-repeat-v4.md](RESULTS-repeat-v4.md)。当前 `history-run` 仍是下述原单题命令。

## 真实历史回归

新增独立的 `SkillDiscovery` 历史任务，不复用已消费的 CSV 留出集。来源是提交 `d0b0c855e2da74a32d60be2b25165d91646b1efa` 及其父提交：长 frontmatter 超过 4096 字节时，旧版漏读禁止模型调用的开关。没有向当前 SDK 注入缺陷。

```bash
# 不调用模型：验证历史旧版出现预期失败，历史修复版全部通过。
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- history-check

# 使用既有 provider 配置；固定 Flash、Anthropic、thinking disabled。
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- history-run
```

`history-run` 先运行对照，再让真实 Dougong Runtime 在旧版源码副本上修复。工具仅允许分页读取目标代码、项目和任务合同，在目标代码内做字面搜索、精确文本替换或哈希校验的行区间替换、两次构建及两次固定公开验收；不提供 git、shell、宿主验收源码或留出集选择器。模型需加载通用 `repository-repair` Skill；历史任务预算为 180 秒、12 轮、12 次模型请求。提交源码冻结后，在新目录中以宿主固定驱动重新构建，运行三条公开与六条新留出检查，并编译既有 `SkillFrontmatter.Split` 二元返回值用法，之后不再调用模型。不能完整读取的技能允许被跳过或保留为禁止模型调用；正常技能必须仍能发现。额外的“全部禁用”合成负对照用于确认验收器不会接受一律关闭的伪修复，它不是历史版本。

最新工作流诊断增加请求级进度提醒（`budget-reminder.v1`）：保留原 Skill 和预算，两次独立运行均完成提交，宿主检查分别为 9/9、6/9。此前静态指令配置完成 1/3；这是小样本、不同配置的任务内观察，不是稳定提升或 Skill 改善证据。详见 [RESULTS-workflow.md](RESULTS-workflow.md) 和 [完整历史](RESULTS-history.md)。

定位与编辑工具：`search_source(query)` 返回至多 20 条匹配行及文件哈希；`read_file` 返回至多 120 行带绝对行号的内容；`replace_lines(source_hash, start_line, end_line, new_text)` 替换含首尾的行区间，空文本表示删除，文件哈希过期时拒绝写入。编辑后返回新哈希；若行号发生变化，需要重新读取相关位置。`new_text` 不含行号前缀。原 `replace_text` 仍要求唯一精确匹配，不做模糊纠正。所有搜索和编辑均固定到 `SkillDiscovery.cs`。

该实验记录提交/blob、源码、任务、Skill、验收器及运行程序集哈希，保存实际会话、传输记录和最终源码。它验证单个真实缺陷的任务内修复能力，不直接证明跨任务 Skill 进化有效。工具限制仍不是 OS 沙箱，沿用下文的可信代码实验边界。结果见 [RESULTS-history.md](RESULTS-history.md)。

## 先验证验收器

需要仓库 `global.json` 指定的 .NET SDK。以下命令不调用模型：

```bash
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- self-check
```

自检会真正编译并运行固定的正确程序，检查所有案例；也会运行可编译但有缺陷的种子程序，确认验收器能发现行为错误。负对照覆盖缺失输出、假完成文本、漏行、错误舍入、字符串金额。技能加载检查使用实际 `SkillTool` 输出，避免 JSON 转义造成误判。

所有运行记录写入被 Git 忽略的 `artifacts/evolution/`。每次创建新目录，保留工作区、会话 JSONL、工具事件、实际请求消息、外部构建日志和结构化报告。

## 运行真实基线

沿用 `ChatClientFactory.TryResolve`：支持现有 Dougong 配置及凭据，也支持 `DOUGONG_PROVIDER_BASE`、`DOUGONG_PROVIDER_MODEL`、`DOUGONG_PROVIDER_KEY`。Anthropic 兼容端点使用 `DOUGONG_PROVIDER_PROTOCOL=anthropic`，必要时指定 `DOUGONG_ANTHROPIC_PATH`。不要把密钥放进 Git 或实验说明。

```bash
# 当前后续实验使用 Flash；端点和密钥继续使用已有配置。
export DOUGONG_PROVIDER_MODEL=mimo-v2.6-flash

# 可选：本实验在 MiMo Anthropic 兼容端点上显式关闭默认深度思考。
# 不设置此项时为 provider-default，不改写提供方参数。
export DOUGONG_EXPERIMENT_THINKING=disabled

# 可选：给两组提供相同的固定公开 development 样例验收工具。
# 默认 build-only；新旧反馈配置不能混合比较。
export DOUGONG_EXPERIMENT_FEEDBACK=public-examples

# 诊断模式：明确要求先通过 skill 工具加载目标技能。
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- run baseline diagnostic development 1

# 正常发现模式：只提供技能目录，由模型决定是否加载。
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- run baseline discovery development 1
```

最后一个参数是每个任务的重复次数，允许 1–3 次。两种模式分别比较，不能混在一起归因。程序启动时打印本次 `report.json` 的完整路径。

单次修复使用新的运行时、dispatcher、模型客户端、持久化日志和工作目录。模型只能通过专用工具读取三个已知文件、替换 `Program.cs`、构建项目，以及加载指定 Skill。宿主随后独立构建并运行待验收程序；模型的“完成”陈述不参加成功判定。

实验工具仅限制工具入口，**不是 OS 沙箱**。编译后的程序按当前账号权限执行。此参考实验只用于可信的合成代码任务；不提供真实业务 API、生产数据或通用 shell。需要更强隔离时，应在专门的容器/VM 环境运行整个实验。子进程会移除名称含 KEY、TOKEN、SECRET 的环境变量，但这不隔离文件系统或网络权限。

## 数据划分与验收

| 集合 | 任务 | 用途 |
|---|---|---|
| development | quoted-fields、money-rounding | 分析失败、生成候选 |
| validation | multiline、bom-and-crlf | 开发期间比较泛化行为 |
| holdout | whitespace-unicode、combined-boundaries | 候选确定后的最终检查 |

该 holdout 已在公开反馈配置下完成一次最终实测，完整记录见最新报告。若后续根据结果修改技能、工具、指令或策略，应另建最终留出任务；不要反复使用这些已查看的任务宣称泛化改善。

每个任务提供相同的完整公开合同及一个任务重点，从相同的缺陷程序开始修复。最终验收数据由宿主保存，不复制到 Agent 工作目录。默认 build-only 模式没有读取样例的工具；public-examples 模式只将 development 的固定样例作为训练反馈公开，validation / holdout 仍不对模型开放。这里的案例是同一程序的边界场景，**不是六种独立业务需求**。

## 让 Agent 获得公开行为反馈

`DOUGONG_EXPERIMENT_FEEDBACK=public-examples` 会给原版和候选加入相同的 `verify_examples` 工具与完成前验收要求。该工具只能构建当前 `Program.cs`、运行固定的三个 development 样例，并返回样例输入、期望值、实际 JSON、退出码和截断的进程诊断；不能指定 split、路径或命令。

每个任务最多执行两次公开验收，每次包括独立构建和样例执行；这与原有 build 工具最多两次的额度分开，仍受整个任务 180 秒预算约束。通过状态绑定当时的源码 SHA-256，修改源码后旧通过不覆盖新版本。报告记录 `PublicExampleCalls`、`PublicExamplePasses`、`PublicExamplesPassedForFinalSource`，比较器拒绝混合不同 `FeedbackMode`。

development 通过在此配置下属于训练表现，不是独立效果证据。模型执行结束后，宿主仍独立构建并运行当前 split 的验收；在 validation / holdout 任务中，工具继续只运行公开 development 样例，不会泄漏这些集合的测试数据。该配置只改变实验侧工具与指令，不改变原版或候选 Skill 文本。

外部验收检查进程退出、输出文件、JSON 类型、精确字段集合、行数、行序、描述文本及 decimal 金额。合同要求引号字段、转义双引号、内嵌换行、BOM、CRLF、无末尾换行，以及 midpoint away-from-zero 舍入。

留出集位于本仓库源码中，是流程约定上的隔离，不是对仓库维护者的保密边界。候选生成器只接收 development 报告。不要将留出结果反复反馈给优化器；若已经用于调参，应另建最终留出集并记录版本。

## 有真实失败时才生成候选

运行 `propose`，后接完整的 **development 原版报告路径**。它要求报告完整，并且存在“已加载原版 Skill 后仍失败”的任务；全部通过、仅未加载技能或环境失败都不会触发改写。

生成器接收公开合同、原版 Skill、development 的生成源码与验收结果；没有文件工具，不接收 validation/holdout 的输入及期望值。它只返回一个不超过 8192 UTF-8 字节、保持同名的 `SKILL.md`，同时保存父哈希和来源任务。

随后使用 `run`，将 `baseline` 参数替换为输出的 `candidate.json` 完整路径；在相同模式、集合和重复次数下运行。`compare` 后接原版报告与候选报告路径，拒绝不完整报告以及模型、端点路径、协议、模式、思考配置、任务集、执行器、重复次数或父版本不同的报告。

比较输出每组成功任务数、改善与回归数、技能加载数、模型调用数、已报告 token、缺报次数和耗时。这里比较的是任务执行成本；候选生成成本另外保存在 proposal 目录的 `usage.json`，评估总投入时必须一并计算。缺报 token 不等于零，汇总的 token 数仅覆盖已报告调用；不猜金额。结果始终是证据报告，不能自动晋级或激活。

完成原版报告后，可用 Python 3 运行同目录的 `check_comparison.py`，后接报告路径。该脚本使用明确标注的合成报告验证比较器的拒绝路径，以及全通过时不调用模型生成候选；这些控制报告不属于真实模型效果证据。

## 预算与故障

每次 HTTP 请求会额外写入 `transport-01.json` 等文件，记录响应头、首字节、首个思考/文本/工具事件的相对时间、SSE 事件计数、终止原因和数值用量快照。观察层不缓冲整个响应，不保存思考正文、工具入参、URL 或授权头；实际请求消息仍保存在原有的 `request-*.json` 中。

`DOUGONG_EXPERIMENT_THINKING` 允许 `provider-default`（默认）或 `disabled`。后者仅在本实验的 Anthropic Messages 路径中显式发送 `thinking.type=disabled`，并拒绝与非空 `reasoning_effort` 混用。它是针对 [MiMo 官方兼容接口](https://mimo.mi.com/docs/en-US/api/chat/anthropic-api-post) 的受控实验配置，不修改 `Dougong.Ai` 的通用协议实现。报告保存 `ThinkingMode`，每个传输快照还保存实际发送的 `SentThinkingType`、输出上限和请求体哈希；必须检查返回中是否仍有思考事件，不能只凭配置标志宣称生效。

`timeline.jsonl` 关联模型请求开始/完成/中断与工具执行事件。排查时区分：

- `headers-cancelled`：未收到响应头；不能仅据此区分网络等待和服务端排队。
- `read-cancelled` 且持续有 `thinking_delta`、没有终止信号：调用在思考流尚未结束时被取消；结合末字节时间判断是否存在长时间静默。
- `StopReason=max_tokens`：提供方明确以输出上限终止，区别于无终止信号的流中断。
- `disposed-after-terminal`：SDK 在终止事件后停止读取，属于正常路径，不能误报为断流。

时间表示本机读取字节或解析完整事件行时的观测值，不是提供方内部计算时间。定期快照使中断前状态可检查；EOF、取消或释放响应时保存最终快照。确定性自检覆盖逐字节 UTF-8 分片、思考流取消、响应头前取消、HTTP 错误、输出上限和过长事件行。

- 一个命令总时限 25 分钟，单任务模型执行 180 秒。
- 每轮最多输出 8192 tokens，最多 8 个工具轮次，最多 12 次模型调用；模型请求的构建最多 2 次。
- 恢复/构建最长 60 秒；每次程序验收最长 10 秒，超时会杀进程树并等待退出。
- 没有精确费用硬上限；调用取消前可能已产生消耗，报告保留缺报与失败调用。
- 环境、provider、轮次/时间预算或缺少运行终态导致的结果标为 `infrastructure-failed`，停止当前批次，不计为 Skill 内容失败。
- 诊断模式没有观察到实际技能加载时，报告无效。
- 报告在请求前及每个任务后保存。中断可能留下不完整报告；比较器拒绝使用，不自动重放。
- 每次模型请求前记录实际消息、工具 schema 与生成选项。记录不含授权 HTTP 头。

返回码：`0` 表示所有任务通过或比较命令完成；`1` 表示有效的任务行为失败；`2` 表示未运行、证据不足以生成候选、配置/预算/基础设施问题或参数无效。`0` 不代表候选改善成立。

## 后续决策

只有观察到可复现的原版失败、且对照实验支持有效候选，才进一步实现首期 B 的不可变版本库、晋级策略、原子激活和会话版本绑定。若原版已经通过，应扩大真实任务代表性或调查技能发现，不通过削弱基线制造改善。

最新开发反馈候选与固定配对结果见 [RESULTS-paired-development.md](RESULTS-paired-development.md)：唯一候选未显示收益，保留原版，验证与最终留出未运行。

已完成八次运行的只读流程诊断，见 [执行与预算诊断](RESULTS-workflow-diagnosis.md)：未生成第二候选，继续保留原版。

第二轮已完成：[第二候选配对结果](RESULTS-paired-development-r2.md)。开发对照原版 1/4、候选 3/4，两改善零退化；冻结候选供后续验证，当前不激活，验证与最终留出未运行。

独立验证已完成：[验证结果](RESULTS-validation.md)。两版均 2/4，零改善零退化；继续保留原版，不进入最终留出或 SDK 扩展，不用验证反馈改写候选。

扩展原版基线已完成：[正式结果](RESULTS-expanded-baseline.md)。新增六题，四题八次正式运行通过 6/8；跨会话锁题一次行为失败、一次编译失败，新保留题和原最终留出未运行模型，没有新候选。一次校准中止及修正记录单列保留。

锁题的只读编译/额度诊断已完成，见 [诊断记录](RESULTS-gate-budget-diagnosis.md)。发现四次公开验证均停在编译阶段，以及第二轮返回已知编译失败哈希；本轮未改工具/预算/Skill，也未运行新模型。

编译优先的工作流独立对照已完成，见 [本轮结果](RESULTS-workflow-ablation.md)：两组整题通过均两次、行为反馈均 3/4，实验组另有一次未提交，保留现有工作流。原 Skill、工具和预算未改变。

预算内编译预检的结构性工具对照已完成，见 [本轮结果](RESULTS-structural-tools.md)：原工具通过 2/4，预检通过 1/4、另一次超时未评分；行为反馈各 3/4，三个可评分配对零整题改善，保留原工具。预检与 build 共用两次额度，用尽后明确回退语法检查；没有新增 Skill 或运行保留评测。

锁题行为诊断已完成，见 [诊断与验收覆盖缺口](RESULTS-gate-behavior-diagnosis.md)：发现多工作区回收漏检与串行许可所有权错误，本地诊断检查 11/11；未改既有分数、未调用模型。下一轮先校准新版开发驱动，再重跑原版基线。

锁题开发验收 v3 已完成校准和原版基线，见 [新版基线](RESULTS-gate-v3-baseline.md)：保留原八项并新增四项；七个历史/合成控制符合预期。原版两次均提交，整题 0/2，一次程序执行超时、一次编译失败，不与旧分数合并。没有新候选。离线控制入口 `gate-v3-check`，正式固定基线入口 `gate-v3-run development`。

逐案例反馈隔离已实现并完成固定四次对照，见 [反馈隔离结果](RESULTS-gate-feedback.md)。校准 12/12；整组两次轮次耗尽未提交、隔离两次提交后编译失败，没有完整可评分配对，不采用为默认机制。实验入口 `gate-feedback-check` 与 `gate-feedback-run development`；后一命令在调用模型前自动校准。

编译诊断关联代码对照已完成，见 [本轮结果](RESULTS-diagnostic-context.md)。校准 24/24，四次均提交；两组整题均 0/2，上下文第二轮 6/12、原响应 10/12，不采用为默认。已回放九次成功编辑并验证两份上下文哈希/正文。入口 `diagnostic-context-check`、`diagnostic-context-run development`，后者在模型调用前自动校准。

末轮提交工具约束已完成，见 [正式结果与先导更正](RESULTS-final-request.md)：门控校准 14/14，正式两组均提交 2/2、整题均 0/2，不采用为默认。限制组两次请求 12 均仅开放 submit_source。已有哈希绑定验证未重复实现；判定规则冲突造成的先导中止单列披露，不混入正式四次成绩。入口 `final-request-check`、`final-request-run development`。

冻结第二候选的四题迁移对照已完成，见 [正式结果](RESULTS-frozen-transfer.md)：固定 16 次，候选通过 4/8，原版 2/8 次尝试、另有一次未提交未评分；七个有效配对两改善零整题回归，来自集合快照和终端呈现。因未评分和重复不稳定，仍不采用或激活，旧独立验证持平结论不变。没有新增候选或运行保留题。入口 `transfer-selection-check` 与 `transfer-run development`。


## SDK 自动进化接入（2026-12-09）

新增隔离的 `sdk-history-check` / `sdk-history-run`，由 `Dougong.Evolution` 实际调度历史代码修复、宿主检查和自动晋级门槛。上文旧研究入口仍保持原有“不自动激活”约束。新入口的晋级仅限 `artifacts/evolution-sdk/history/store`，不影响生产或已有研究版本。首轮真实基线不完整，停止在生成前，未使用两道保留题。见 [接入说明](sdk-history/README.md) 与 [首轮结果](RESULTS-sdk-history.md)。

第二批已另行冻结并完成真实Skill进化评测，十六次明确提交、八次基线完整，两版候选均未保留，原版未晋级。见 [第二批结果](RESULTS-sdk-history-v2.md)，不与首批超时结果合并。
