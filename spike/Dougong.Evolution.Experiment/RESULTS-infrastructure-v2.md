# 参数解码与多区间编辑：基础设施 v2

2026-12-07。已修复共享参数解析器遇到重复键时抛出的异常路径，并增加带版本校验的整批编辑工具。新配置四次开发集复测中，一个完整提交为 8/9，其余三次耗尽轮次；没有证据表明整体完成情况改善。后台作业题的三次批量编辑均成功，未发生过期哈希拒写。本轮不生成候选 Skill。

后续提交前语法检查和四次独立复测见 [RESULTS-syntax-v3.md](RESULTS-syntax-v3.md)；本文件保留 v2 配置与结果。

## 原因与代码修正

旧版 WireFormatHelpers.ParseArguments 对 JSON 对象直接调用 ToDictionary；同名顶层字段会抛 ArgumentException，原 catch 只处理 JsonException。构造包含重复 source_hash 的固定参数可以复现与原日志一致的异常。原运行没有保存原始参数流，仍不能断定重复最初来自提供方还是流组装，修正针对已确认会崩溃的公共解析路径。

三个协议的 Flush 现在通过同一个 CreateFunctionCall 入口：递归检查对象属性名唯一性，拒绝顶层、嵌套、数组对象内及转义后同名的键，包括重复同值；畸形 JSON 或非对象参数也显式标记解析失败。不会选择“第一个/最后一个”值，也不会让它变成空参数成功调用。FunctionCallContent.Exception 把映射失败传递到运行时；运行时在派发前将该轮归为 InvalidModelResponse，整批不执行。它不会自动修补或重试歧义参数，也不保证模型之后必然提交正确参数。

修改限于 ChatWireFormat.cs、三种协议解码器，以及 LoopAgentRuntime 对映射失败标记的检查。没有改变公共签名，未覆盖 Runtime 内其他既有未提交改动。

另一处问题来自同批独立 replace_lines 调用：都带同一份哈希，但第一个写入已改变版本，后续拒写是正确保护。新增 apply_edits：一个 source_hash 加 1..16 个互不重叠的行区间，全部坐标针对同一原始快照。先检查整批范围、重叠、schema、大小及版本，再按原始坐标构造完整结果，写到同目录临时文件后替换目标。任一校验失败则整批不写；保持 CRLF/LF、未编辑内容及末行换行风格。保留过期哈希拒写，未通过自动换哈希或猜测行号绕过校验。

原 replace_lines 仍可单处使用，其说明明确要求多处编辑使用一次 apply_edits，而不是同批多次使用旧哈希。路径权限未扩张：仍只有该题唯一可写目标，不允许模型选择其他路径。

## 检查

新增回归检查先在修复前得到 43/47：三种协议的歧义参数检查及运行时“不执行被标记调用”共四项失败。修复后自检 47/47，见 最终 checks.json (`../../artifacts/evolution/20261207-031348-self-check-f448e7d9/checks.json`)；修复前记录保留在 checks.json (`../../artifacts/evolution/20261207-030928-self-check-920c81b7/checks.json`)。

原有 wire 套件 17/17、failure 套件 7/7 通过。适配器和编辑工具检查 36/36，包含八项新检查：原快照多范围定位、过期版本、重叠拒写、后续非法范围不留下前一处修改、路径/schema/数量约束、最终大小约束、相邻范围与换行风格、预取消无写入/临时残留。见 tool-checks.json (`../../artifacts/evolution/20261207-031220-corpus-adapter-check-3283c951/tool-checks.json`)。开发题历史旧版/修复版对照仍全部符合原预期。构建零警告、零错误。

## 新配置与四次独立复测

标识为 corpus-adapter.v2、strict-unique-properties.v1、atomic-edits.v1；保存新 Runner/Agent/Ai 程序集哈希。原任务集 catalog、历史源码、行为驱动、任务合同、原版 Skill、静态系统提示和 budget-reminder.v1 都不变。模型仍为 Flash / Anthropic / thinking disabled，单次仍为 180 秒、12 轮、两次构建、两次公开验收。仅开发题、各重复两次；运行期间没有修改配置或追加试跑。

| 任务 / 重复 | 请求 | 模型阶段秒数 | 终态 | 最终宿主检查 |
|---|---:|---:|---|---|
| shell-home / 1 | 12 | 48.85 | ToolRoundLimitReached | 未评分 |
| shell-home / 2 | 11 | 72.38 | Completed / task-failed | 8/9 |
| job-retention / 1 | 12 | 64.44 | ToolRoundLimitReached | 未评分 |
| job-retention / 2 | 12 | 53.38 | ToolRoundLimitReached | 未评分 |

shell-home 两次都选择单区间编辑。第一轮额外请求了第三次公开验收，被预算保护拒绝；第二轮出现一次过期哈希拒写，最终仍形成有效但不完全正确的提交。有效失败只有一次，尚不能声称可复现。

job-retention 两次分别使用一次、两次 apply_edits，三次批量提交全部成功，无过期哈希错误；之前 v1 两次该题共出现 21 次过期哈希拒写。新工具解决了这些提交的版本依赖，但模型修改仍有行为/编译错误，修正过程中耗尽轮次。不能把局部提交成功解释成任务修复成功，也不能从先后不同配置的小样本宣称完成率改善。

本组没有再次观察到重复键错误；这只是四次运行的观察，确定性检查才是该异常路径已被修正的直接证据。三个未完成样本不运行最终验收，不计为 Skill 行为失败，不用它们生成候选。

## 证据与后续

manifest.json (`../../artifacts/evolution/20261207-031432-corpus-baseline-518e7345/manifest.json`)、report.json (`../../artifacts/evolution/20261207-031432-corpus-baseline-518e7345/report.json`)、diagnostics.json (`../../artifacts/evolution/20261207-031432-corpus-baseline-518e7345/diagnostics.json`)。同题两次工具 schema 一致；提交哈希与保存文件一致。47 次 HTTP 请求均为 200、实际 disabled、有终止信号，未观察到 thinking 事件。验证/最终留出任务 ID 和 acceptance 案例名称未进入模型请求，模型密钥未写入项目或实验文本文件。

旧 v1 基线独立保留在 [RESULTS-corpus-development.md](RESULTS-corpus-development.md)，不能与本组混作同配置重复。当前仍主要受限于有限轮次下的代码修正和收尾，只有一个新的有效行为失败，尚未满足生成候选的证据条件。下一步应在公开开发会话内分析编译诊断、编辑选择与轮次分配，再明确是否需要新的通用工作流调整。验证与最终留出继续保留，未生成或激活 Skill。
