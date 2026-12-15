# 首期 A：首次真实运行结果

2026-12-04。**实验设施已跑通；当前开发案例没有提供需要改进 Skill 的有效失败信号。未生成候选，未激活任何改动，暂不启动首期 B。**

## 运行条件

- 模型：`mimo-v2.6-pro`；用户提供的 MiMo Token Plan Anthropic 兼容端点。
- .NET SDK：`11.0.100`；平台：本机 macOS。
- 使用正式 `ChatClientFactory`、`LoopAgentRuntime`、`ToolDispatcher`、`SkillDiscovery`、`SkillTool`、`JsonlAgentStore`、`UsageRecordingChatClient`。
- 最终配置：每次模型请求最多 8192 输出 tokens，任务最多 8 个工具轮次、12 次模型调用、180 秒模型执行时间；模型请求构建最多 2 次。
- 每个任务、每种模式运行 1 次。两个命令使用独立客户端、运行时、日志和工作目录，曾同时运行；不使用耗时差异判断模式优劣。
- 相同初始缺陷程序、公开行为合同和原版 Skill；仅模式不同，诊断模式明确要求先加载技能。
- validation / holdout 没有进行真实模型执行，也没有用于生成或筛选候选。验收器自检使用这些探针验证正确性。
- 凭据没有写入源文件、请求快照或报告。下列 token 数是 SDK 记录的已报告调用量，不作账单金额解释，也不补猜缓存计费。

最终报告的哈希：

| 项 | SHA-256 |
|---|---|
| 原版 Skill | `45777FCF5996A6FD1E0DD1E4EE51F4EE7999A88BA363BBD9B113127D043F78D6` |
| 任务及探针集合 | `308C333F38D7F1646949C9B0D6E26628A11C61F761B4EDA4DF7B9E02F9DBB95E` |
| 执行器及相关程序集/配置 | `23286E83E94C7EEB6104B5635C2DD70587E765EACCE5F53778067B5153DC0BB8` |

## 验收器及比较器

| 检查 | 结果 | 本地证据 |
|---|---|---|
| 正确程序实际构建、运行，以及错误产物/缺陷程序负对照、真实技能加载识别 | 19/19 | checks.json (`../../artifacts/evolution/20261204-011253-self-check-e9df8764/checks.json`) |
| 模型、端点、模式、任务集、执行器、父版本不一致；报告缺失、重复、基础设施失败；无失败信号时不生成候选 | 12/12 | checks.json (`../../artifacts/evolution/comparison-controls-kgufmpgv/checks.json`) |
| 独立实验工程构建 | 0 警告、0 错误 | `dotnet build spike/Dougong.Evolution.Experiment -c Release -v quiet` |

比较器检查中的候选报告是人工构造的控制数据，不是模型生成的候选，不计入效果结果。

## 最终真实结果

| 模式 | 任务 | 实际加载 Skill | 外部行为探针 | 模型调用数 | 已报告 tokens | 耗时（秒） |
|---|---|---|---|---:|---:|---:|
| diagnostic | quoted-fields | 是 | 2/2 通过 | 4 | 11911 | 76.1 |
| diagnostic | money-rounding | 是 | 1/1 通过 | 4 | 12873 | 86.2 |
| discovery | quoted-fields | 是 | 2/2 通过 | 5 | 20674 | 145.2 |
| discovery | money-rounding | 是 | 1/1 通过 | 4 | 9488 | 69.0 |

最终四次任务执行均正常结束，外部验收全部通过，用量记录没有整次缺报。正常发现模式中，模型自主选择并成功加载了原版 Skill。

原始记录：

- 诊断模式报告 (`../../artifacts/evolution/20261204-011250-baseline-f39a3413/report.json`)
- 正常发现模式报告 (`../../artifacts/evolution/20261204-011251-baseline-967d84da/report.json`)

每个任务目录保存 `workspace/Program.cs`、`session.jsonl`、`events.jsonl`、`request-*.json`、`host-build.txt`；宿主验收的 CSV、JSON 和进程输出在该任务的 `verification/` 下。

这些是同一程序的少量合成边界场景；没有无技能对照，也没有候选版本对照。**不能据此声称原版 Skill 造成了成功，不能声称系统已经实现有效进化。**

## 调试过程与无效运行

1. 最初的加载识别逻辑在 JSON 序列化文本中搜索 `<skill_content`，被默认 Unicode 转义影响，将一次真实加载误判为未加载。已改为读取解码后的 `ok/name/content` 字段，并加入真实 `SkillTool` 回归检查。该次报告保留为无效数据：初始报告 (`../../artifacts/evolution/20261204-005828-baseline-26fadd03/report.json`)。
2. 4096 输出 token 配置下，诊断模式两个任务通过；正常发现模式的两次独立运行在首个任务中均出现模型流失败，分别观察到 1345 和 1289 条 SSE 数据帧但无可解析内容。这些失败归为基础设施问题，不计为 Skill 内容失败：第一次 (`../../artifacts/evolution/20261204-010220-baseline-0644bb16/report.json`)、第二次 (`../../artifacts/evolution/20261204-011012-baseline-20ca7a0a/report.json`)。
3. 独立传输探针观察到 MiMo 返回 `thinking_delta`、`signature_delta`、文本和工具调用；探针不是原始失败流的完整抓取，不能确认根因：探针计数 (`../../artifacts/evolution/20261204-010220-baseline-0644bb16/quoted-fields-1/transport-probe.json`)。
4. 为检查输出预算因素，将两种模式统一改为 8192 后重跑，得到上表结果。执行器哈希随预算改变，因此不将旧结果混入最终统计。新配置通过不证明协议故障已经修复，也不排除随机输出差异。

`artifacts/` 按仓库现有规则忽略，原始证据保存在本机，不随源代码提交。本文保存结果摘要和定位路径；换机器需按 [README](README.md) 重新运行。

## 下一步

当前停止在首期 A 的效果验证关口：没有“加载原版 Skill 后仍失败”的有效开发任务，`propose` 已验证会返回 `NO CANDIDATE`，不会调用模型强行生成改动。

后续优先收集真实任务中重复出现的失败，整理为初始状态固定、验收可执行的新任务集；保留现有普通案例作为回归检查。若问题只是技能选择或运行协议，分别处理装配或基座问题。只有在出现可复现的内容缺陷、并验证出有效候选后，再投入首期 B 的版本库、晋级与激活机制。

候选生成的真实模型路径、原版/候选效果比较及最终留出验证，本轮均未执行；现有结果不足以评价它们的实际效果。
