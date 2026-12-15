# 显式终结提交：基础设施 v4

2026-12-07。新增 submit_source 后，四次预定开发运行均产生明确提交并进入独立评分：两次通过（9/9、7/7），两次失败（构建失败、6/7）。本组不再因为缺少额外完成回复而丢失评分，但不能据此认定模型修复能力提升。两题均一次成功、一次失败，尚未证明行为失败可复现，未生成候选 Skill。

同配置后续六次独立重复及合并观察见 [RESULTS-repeat-v4.md](RESULTS-repeat-v4.md)；本文件保留原先四次基线。

## 事先定义的新合同

此前规则要求 SDK 的 Completed 终态。最后一轮 verify_examples 即使通过，也要再请求模型给出无工具回复才能产生该终态；额度耗尽后仍按旧合同记为未完成。本轮没有回算任何旧结果，而是启用独立版本 explicit-submit.v1 / corpus-adapter.v4。

模型必须调用 submit_source(source_hash)，且该响应只能有这一条工具调用。工具检查当前目标哈希、冻结副本并写回执；提交不运行额外测试、不要求公开检查已经通过、也不宣告成功。模型可以在预算内明确提交未修好的当前尝试，宿主仍用原有检查把它评分为失败，而不是把提交包装成通过。

宿主在收到工具完成事件后，回读会话的已提交记录，检查单独声明、匹配哈希的开始记录、成功完成记录及冻结文件哈希，才接受终结提交。仅有工具内回执不足以授权评分；完成记录写入失败、哈希不匹配或提交/编辑混批都会拒绝。提交后工具不允许继续编辑；宿主停止 SDK 枚举，不再发出模型请求，再从冻结副本到新目录用固定驱动重新构建并验收。

宿主终态记为 Submitted；SDK NativeOutcome 保留实际值，本组为 null，不伪造 SDK RunFinished(Completed)。会话末尾的宿主决策保存在 host-submission-decision.json，这些基准会话按终结提交结束，不作为继续对话的 SDK 会话恢复使用。

新规则仍要求实际加载原版 Skill。文本回复、未提交的预算耗尽、提交事件未成功记录都不能评分。旧单题模式保留原 Completed 规则。

## 工作流与身份

新提示 budget-reminder.submit.v1 每轮报告当前哈希和剩余请求，要求公开检查通过后立即提交，并为第 12 次请求保留明确提交意图。最后一轮提交不需要额外模型回复。原 Skill、任务合同与行为驱动、SDK、语法解析器、180 秒/12 请求预算均不变；终结规则、系统/工作流提示和工具版本变化，单独记录新哈希。此前 frozen budget-reminder.v1 作为 base 配置保留，未改写。

报告版本为 corpus-development-baseline.v2，区分 NativeCompletedTrials、SubmittedTrials、ScoredTrials 和 SuccessfulTrials，避免把可评分性与行为正确混为一谈。同样的提交协议将用于今后候选对照；不与 v1-v3 混作同配置重复。

## 检查

适配器与工具检查 53/53，包含十一项提交检查：错误版本/路径/选择器拒绝、冻结及后续拒写、提交不等于验收成功、工作区修改不影响快照、快照篡改拒绝、最后一轮无需额外回复、停止后续模型调用、混批拒绝、完成日志提交失败拒绝、已记录哈希错误拒绝，以及新旧协议和 Skill 加载前置条件。检查使用真实 LoopAgentRuntime、ToolDispatcher、JsonlAgentStore 与确定性假模型；特别覆盖 SDK 在完成记录提交失败时仍可能先投影 ToolCallCompleted 的路径。

tool-checks.json (`../../artifacts/evolution/20261207-063909-corpus-adapter-check-ed55cbd9/tool-checks.json`)，自检 47/47：checks.json (`../../artifacts/evolution/20261207-064123-self-check-9edb5be3/checks.json`)。开发历史对照全部符合预期，保留任务入口仍在 provider 调用前拒绝。未扩大模型可读路径，没有引入路径/隐藏检查选择器。权限仍是可信代码实验边界，不是 OS 沙箱或独立断电持久性证明。

## 四次预定复测

| 任务 / 重复 | 请求 | 模型阶段秒数 | 宿主终态 | 最终验收 |
|---|---:|---:|---|---|
| shell-home / 1 | 7 | 37.49 | Submitted | 9/9 |
| shell-home / 2 | 12 | 105.55 | Submitted | 构建失败 |
| job-retention / 1 | 11 | 57.72 | Submitted | 7/7 |
| job-retention / 2 | 12 | 44.82 | Submitted | 6/7 |

第二次 shell-home 的 public 和 acceptance 都停在构建失败；原始报告为两条 build 检查失败，**不是运行了两条行为案例**。它是明示提交的错误产物，按新合同属于 task-failed。第二次 job-retention 是可编译但行为不全符合合同的提交。两个成功样本都完整通过本题已有检查，但每题两次结果不一致，不能据此认定失败稳定复现或泛化效果。

两次提交发生在请求 12，直接验证最后一轮可以终结。四次均单独调用 submit_source，回执与会话声明/开始/完成记录哈希匹配，验收使用的冻结副本哈希相同。没有提交后的模型请求，也没有伪造原生 Completed 事件。运行期间未改变配置，未追加试跑。

## 证据与下一步

manifest.json (`../../artifacts/evolution/20261207-064234-corpus-baseline-f333d91b/manifest.json`)、report.json (`../../artifacts/evolution/20261207-064234-corpus-baseline-f333d91b/report.json`)、diagnostics.json (`../../artifacts/evolution/20261207-064234-corpus-baseline-f333d91b/diagnostics.json`)。各子目录的 handoff/receipt.json、handoff/source.cs、repair/session.jsonl、repair/host-submission-decision.json 和 sealed-submission 保存完整提交链。runner-snapshot 保存与 manifest 匹配的运行程序集及依赖。

42 次 HTTP 请求均为 200、显式 disabled、有终止信号，未观察到 thinking 事件。四次都实际加载原版 Skill；同题工具 schema 一致。验证/最终留出任务与 acceptance 名称未进入请求，未保存模型密钥。新组的四次可评分性是协议观察，不是对旧三个未完成样本的成功补算。

下一步在固定 v4 配置下事先确定新的独立重复次数，检验行为失败能否复现，再决定是否生成候选；不能选择性只重试失败运行。验证与最终留出仍保留，不进入自动激活或 SDK 扩展阶段。
