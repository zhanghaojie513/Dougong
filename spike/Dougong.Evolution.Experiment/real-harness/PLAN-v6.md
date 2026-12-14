# batch-v6：分离失败依据与成功保护证据（首个提供方调用前冻结）

本批由用户在batch-v5建议被拒绝后重新明确授权。只运行本批一次，不补跑或替换v4/v5，不在本批失败后继续新增批次选赢家。目录/claim/隔离库独立为`artifacts/auto-harness-real/batch-v6`、`batch-v6.claim.json`。完整继承[PLAN-v5](PLAN-v5.md)的执行profile及质量/资源门槛，仅修改证据建议接口和引用审计。

## 证据接口

v5没有真实任务执行，因此继续使用最后的实际开发数据batch-v4八次原版/候选尝试，3失败、5成功。全部为已消费开发数据，本批是自适应后续研究，不声称独立新开发集。旧文件逐份核验/复制，证据清单保存每次观察对应的源文件SHA256、真实Passed、检查和度量。

宿主为每次观察生成不可变、唯一编号：失败前缀F-，成功前缀S-。同一TaskId可以对应不同尝试的失败与成功编号，不以任务名猜测成败。模型输入明确分为：

- FailedEvidence：真实失败、实际失败检查、此前通过检查、失败反馈和出处。
- SuccessProtectionEvidence：真实成功、NoObservedFailures=true、实际通过检查和出处。**不发送误导性的空失败反馈字符串。**

一次真实建议返回精确JSON `{executionProfile,hypothesis,failedEvidenceIds,protectedSuccessEvidenceIds}`。失败编号非空、唯一且必须来自真实失败组；成功保护编号必须恰好覆盖全部真实成功观察且不重复。未知编号、混合角色、漏掉成功保护、重复编号均拒绝；不手改模型引用，不回退到旧sourceTaskIds字段，不重新生成。

建议中只有合法失败编号映射出的TaskId可进入SDK SourceTaskIds；成功保护编号另存证据绑定，绝不当成失败来源。重新跑原版后，只取这些原已引用失败任务与新基线真实失败的交集，保存重放绑定；资产与假设不改，没有交集或基线全通过则停止。保护案例是有出处的方案约束和审计信息；晋级仍按新配对基线的原有逐题/逐检查不退步门槛判断，不把旧成功代码或旧分数补入新对照。

## 不变的能力与评测

候选只能选择已经实现的`source-validation-contract-v3`，否则retain-original并停止。代码为宿主工程实现，非模型生成。SystemPrompt/method与原版逐字一致，ToolPolicy.Target/完成证据策略沿用v5；真实超时仅失败交接，行为合同独立审查、精确源码引用、负向缺字段规范化、去重工具描述、哈希绑定、额度后编辑锁及真实提交保持。

同一真实Git历史任务集，catalog SHA256 `04EF70826E743F7CC80A5F3E7FFFA1E180BAF77A7DA05388BE02B581462C90B6`。开发manifest-snapshot/workspace-gates/resource-base/terminal-margin；保留plan-readonly/stream-sentinels。原before/after/blob、只读支持文件、合同、驱动、公开/独立验收案例和划分不变。

先无模型24项历史控制、既有73项工具控制、8项角色引用控制全部通过；这些不计真实修复效果。建议/证据绑定/完整包版本在新题前封存；新基线4题、候选4题，开发门槛全通过才执行原版/候选各2题保留。单轮、一次重复、最多12次任务，一次建议，无重生成。小样本不作统计显著性或因果承诺。

模型mimo-v2.6-flash / Anthropic / thinking disabled，无reasoning_effort。每题420秒；**修复+审查共享12次实际提供方请求**，审查最多2次、2048输出、45秒HTTP。正常输出8192，强制验证/提交256，上下文128000。build2/public2，submit内检查同池。180秒或修复请求`11-已用审查调用`起仅提交。引擎55分钟、命令65分钟。

质量为原有独立行为检查整题0/1；开发平均质量增幅≥0.05，逐题质量和任何旧通过检查不得退步；耗时比≤1.5、**token比≤1.25**。不提升为1.30，也不更换目标规避质量增幅。保留质量/行为不退步，同资源门槛，无须再达开发增幅。审查意见不是行为裁判，超时负证据永不算成功。

总token预算2,000,000，递归累计实际修复/审查Anthropic input+output+cache_read+cache_creation，预生成用量单列并扣减引擎预算，本地重放0。缺usage/终止信号不能用0代替，受预算约束时停止。金额单价未知、金额null，预先关闭金额门槛，KnownCost=0不是免费。

稳定EvaluationSetId `expanded-history-04EF7082-sdk-acceptance-v1`与全局claim`artifacts/evolution-sdk/history/reserved-expanded-validation.claim.json`不变。仅开发门槛通过才启用保留，开始即永久占用，不改名重试，不将保留反馈回流生成。

全门槛通过才由SDK CAS激活本批隔离库；核对旧会话绑定原版、新会话解析当前profile。失败保留原包。宿主profile适配器仍是必需，不假称通用SDK自行发明/部署实现。无生产配置、版本/API基线、发布、commit或push变更。

留存原始建议、证据清单/绑定/重放映射、源码/二进制/协议快照、原始修复与审查HTTP、提交/代码哈希、门槛、保留占用及激活/会话绑定。结束后报告本批实际结果；过去否定结论保持原样。
