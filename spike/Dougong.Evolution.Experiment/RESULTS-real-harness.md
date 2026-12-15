# 真实应用 Auto Harness：首批结果（2026-12-10）

本批结果为 **NoImprovement**：真实反馈进入应用能力路径，原版四道真实历史修复任务完成并通过三道；一次真实模型生成的候选在合法性校验阶段被拒绝，未进行候选任务评测、保留题验收或自动晋级。尚未取得真实改善及成功晋级的证据。

## 场景与冻结协议

使用仓库历史提交中的原始缺陷，固定 before/after/blob、支持文件、合同、驱动与检查。没有种入缺陷、脚本模型或手写候选。优化对象是应用能力包的 SystemPrompt/method，没有 Skill 资产。原始修复方法、128000 上下文、8192 输出、八个工具和 compiled/task 完成检查实际通过 PinnedHarnessSession.CreateRuntime 装配。

反馈来自历史运行 `20261207-023146-history-2b7abc09`：模型原生 Completed，独立验收失败。源会话、报告与封存代码逐字复制并核验哈希；新增反馈明确标注 `HOST_AUTOMATED_ACCEPTANCE, NOT HUMAN RATING`。Intake 将其关联到真实助手消息及完整运行，宿主诊断选择 Application 路径；该诊断是待验证假设。

调用前冻结的[协议](real-harness/PLAN.md)：mimo-v2.6-flash、Anthropic、thinking disabled；单轮单次，不补跑；每题最多420秒/12请求，180秒或第11请求进入提交阶段；原版/候选质量、行为、时间与 token 门槛相同。只有开发门槛通过才能开启两道此前未做模型评测的保留题。金额单价未知，事先明确关闭金额门槛。

## 实际结果

| 开发任务 | 明确提交 | 独立验收 | 请求 | 报告 token（含缓存） | 宿主秒数 |
| --- | --- | --- | ---: | ---: | ---: |
| manifest-snapshot | 已提交 | 通过 | 6 | 30,809 | 15.25 |
| workspace-gates | 已提交 | 编译失败 | 11 | 148,921 | 156.65 |
| resource-base | 已提交 | 通过 | 8 | 169,286 | 47.23 |
| terminal-margin | 已提交 | 通过 | 6 | 70,179 | 15.21 |

四份提交均有持久化 submit_source 成功记录，源码封存哈希一致；没有把宿主接受提交伪装成原生 Completed。workspace-gates 提交含未定义 SharedPool、_shared0 等编译错误。语法保护没有覆盖符号解析和完整构建，故提交可靠性与任务正确性仍需分开判断。

优化器仅接收开发失败 workspace-gates 的合同、检查与度量，未收到保留题。真实生成调用一次，HTTP200、end_turn、终止信号与用量齐全，耗时约9.26秒，报告3,937 token。引擎记录 `Invalid candidate: InvalidDataException`，随后停止。

**无法确定具体拒绝原因。** 原批次仅保存请求、传输元数据及异常类型，未保存模型响应正文和详细校验异常；只存在原版 bundle。不能据此断言是引用错误、包结构错误或未修改提示，也不能将其报告成“候选质量未达标”。候选任务执行数为0，因此没有同配置前后效果对照。

任务报告 token 合计419,195；加生成调用共 **423,132**。金额为 unknown/null；引擎 KnownCost=0 只是已知部分累加，不能解释成免费。

原版仍为 Revision1，旧会话绑定保持，新会话也采用原包。plan-readonly、stream-sentinels 未执行，保留集未占用，生产配置未变。退出码0表示正常结束于不晋级分支，不代表有效改善。

## 证据与核查

- 原批次结果 (`../../artifacts/auto-harness-real/20261210-013656-run-3317a519/result.json`)、冻结计划 (`../../artifacts/auto-harness-real/20261210-013656-run-3317a519/plan.json`)和同目录 trials、optimizer、feedback-source。
- 只读审计回执 (`../../artifacts/auto-harness-real/20261210-013656-run-3317a519/audit.json`)：来源副本一致、真实会话关联、24/24历史控制、46/46工具控制、实际 bundle 配置、提交记录与源码哈希、原版保留、保留题未用、原始传输 token 核算全部通过。
- 可重复只读核查：`python3 spike/Dougong.Evolution.Experiment/real-harness/audit.py`，不调用模型。
- 批次后实验脚本 self-check 47/47；real-harness-check 再次通过来源/反馈路由、24/24历史控制和46/46工具控制（`20261210-055452-check-b86a4ec8`），均无提供方调用。候选响应及解析结果留档已补到后续 runner；原批次 runner-source 快照与结果保持原样，缺失响应不能补造。
- SDK 候选拒绝日志已增加固定规则标识：development-grounding、bundle-schema、identity-and-required-checks、tool-envelope、bundle-import、distinct-content。不会将模型正文写入 SDK 日志。新增回归核对非法引用、删减完成检查及重复候选被拒绝时的具体规则、生成用量入账、原版保留和保留集未用；Evolution 测试 **109/109**。这些是批次后可诊断性修复的测试，不构成真实效果证据，也未替换既有包或旧验收哈希。

本批证明了真实任务执行、真实反馈路由、开发数据生成候选以及拒绝后保持原版的路径。成功的“候选评测→保留验收→晋级”仍只有既有构造测试覆盖，不能与本批混算为真实正向验收。

## 下一项工作

可诊断性缺口已补齐；仍需用下一次真实生成的原始输出判断是否收窄生成格式。下一批须另行预注册、保留本批否定结果，不重新执行 batch-v1，也不改名复用已消费保留数据。仅在合规候选通过开发门槛后，才继续保留验收与隔离库晋级；不为凑齐流程强行晋级。
