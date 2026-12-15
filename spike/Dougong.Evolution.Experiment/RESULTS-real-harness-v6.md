# batch-v6：证据引用修复通过；基线截断无交接，停止候选评测

本批结果 **IncompleteEvaluation**。分离的失败依据/成功保护接口已通过一次真实建议校验：3条失败观察、5条成功保护全部正确绑定，合规候选已在新题前封存。新的四次原版基线中，三题通过、一题未完成；SDK未执行候选评测或保留验收，隔离库保持原版Revision1。**没有新的同配置配对效果或晋级证据。**

## 已完成的证据引用修复

宿主从最后真实开发数据batch-v4读取八份实际观察，核验报告Passed与检查结果一致、源文件SHA256，赋予唯一观察ID：失败F-、成功S-。同一任务不同尝试可同时有失败与成功，引用不再仅用含义不明确的TaskId。

模型输入分成FailedEvidence与SuccessProtectionEvidence；成功明确为Passed/NoObservedFailures，不再发送“Actual host checks: []”这类会被误读为空证据的失败反馈字符串。输出严格为`executionProfile,hypothesis,failedEvidenceIds,protectedSuccessEvidenceIds`。

失败引用非空、唯一且只能指向真实失败；成功保护引用必须完整且唯一地覆盖全部成功观察。混用角色、未知ID、重复ID、漏保护均被拒绝。只有失败ID对应的任务进入SDK SourceTaskIds；成功保护另存绑定，不能被转为失败。新基线之后才可按真实失败取原引用交集，不能改变候选或重新生成。

此次真实建议正确引用3条失败、5条成功保护，SDK失败来源仅resource-base/workspace-gates。模型原始输出、证据清单、源哈希、两类绑定和失败TaskId映射均已留档。因为基线不完整，后续重放阶段未启动，不能宣称它已完成候选配对。

## 独立冻结及实际运行

[PLAN-v6](real-harness/PLAN-v6.md)在提供方调用前冻结。前五批结果、claim和隔离库保持。本批仅修复建议接口，执行profile仍为宿主已实现的`tools-source-validation-contract-v3`，SystemPrompt/method逐字不变，原Git历史任务、before/after/blob、支持文件、合同、驱动及全部行为案例不变。开发已消费，属于自适应后续研究，不能当新开发集。

零模型检查24/24历史控制、81/81工具控制通过；其中8项新增引用控制验证角色混用、重复、未知、漏保护、空失败及同任务混合成败情形。这些不计作真实修复效果。构建零警告、零错误。

一次真实建议生成合规候选`95B432DBB2D7…`，在新任务前完成包结构校验与封存，原版仍为`B90912220FB0…`。

| 新原版基线 | 实际结局 | 报告token |
| --- | --- | ---: |
| manifest-snapshot | 通过7/7，已提交 | 46,526 |
| workspace-gates | 原生Completed，无submit；未完成 | 18,011 |
| resource-base | 通过7/7，已提交 | 196,407 |
| terminal-margin | 通过7/7，已提交 | 69,305 |

不能把此表当作“3/4对候选”的效果比较：**候选任务执行数0**。`result.Candidate=null`表示没有经评测保留的最佳候选，不代表此前未生成/导入合规包。

## 新阻塞的真实链路

锁题第3次修复模型调用持续约289秒，以HTTP200、完整SSE结束信号和`stop_reason=max_tokens`返回，实际输出8192 token。它没有工具调用或成功submit。原生SDK给出Completed，宿主没有将其当作任务完成：无持久明确交接，故记为未完成。

该尝试总修复耗时约294.48秒，实际只发出3次修复请求；**不是HTTP超时、420秒任务截止或用量缺报**。传输、原生结局、模型响应和submit缺失均有持久记录。当前运行时纯文本无工具路径会返回Completed，但仍需进一步核查截断结束原因的跨层处理，不能把原生Completed解释成修复成功。

宿主正确拒绝未交接结果，SDK在四题基线结束后返回`Baseline incomplete; no optimization.`。这里“no optimization”是没有启动SDK内候选重放/评测；不能抹掉已经发生的一次预生成建议。

截断交接诊断 (`../../artifacts/auto-harness-real/batch-v6/20261210-075945-run-e03c52ec/truncation-handoff-diagnosis.json`)保存具体传输信号、实际用量、原生Completed、零submit记录和耗时。本批不补发收尾调用、不补跑锁题、不更改结果为普通失败。

## 门槛、用量及隔离状态

质量仍整题0/1，开发增幅至少0.05、逐题及旧通过检查不退步、耗时比≤1.5、token比≤1.25；修复+审查共享每题12次请求、420秒，build2/public2，总token2,000,000。没有降低门槛以通过不完整基线，也没有改成资源效率目标。

四次基线用量330,249 token，预生成建议15,295，总已报告 **345,544**；本批所有实际模型调用结束/usage齐全，金额单价未知、金额null。没有候选或保留任务，因此没有可比较的资源比率或通过增幅。

原版保持Revision1，旧会话绑定保持，新会话仍用原版`tools`。plan-readonly与stream-sentinels未执行，全局保留claim不存在，无保留集反馈消费或生产配置改变。无版本/API基线、发布、commit或push变更。SDK晋级机制未关闭，只是本批没有达到启动后续验收的条件。

## 下一项必要工作

证据引用已获得真实校验通过的证明，下一项阻塞转为**截断/原生完成后的交接收尾**：在仍有剩余时间和共享请求额度时，设计有界、只允许submit_source的收尾；源码不再编辑，仍要求真实提交哈希/持久记录，不能伪造Completed、加预算或把未提交当成功。须先用本次截断轨迹验证，再另立协议，不能向本批追加调用。

完整结果 (`../../artifacts/auto-harness-real/batch-v6/20261210-075945-run-e03c52ec/result.json`)、只读审计 (`../../artifacts/auto-harness-real/batch-v6/20261210-075945-run-e03c52ec/audit.json`)、证据绑定 (`../../artifacts/auto-harness-real/batch-v6/20261210-075945-run-e03c52ec/optimizer/evidence-bindings.json`)、原始建议、plan、源码/二进制/协议快照及每题会话均已保存。可用`python3 spike/Dougong.Evolution.Experiment/real-harness/audit-v6.py`只读复核，无模型调用。
