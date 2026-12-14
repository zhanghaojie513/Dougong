# 真实 Auto Harness batch-v3：结构性验证执行约束（调用前冻结）

用户在batch-v2真实配对退步后授权新批。前两批结果、源码/响应、claim和隔离库均保留。本批独立 `artifacts/auto-harness-real/batch-v3` 与 `batch-v3.claim.json`，一次性运行，无补跑、重生成、手修提交代码或按中途结果改规则。

## 真实任务及数据范围

同一真实Git历史缺陷集，catalog SHA256 `04EF70826E743F7CC80A5F3E7FFFA1E180BAF77A7DA05388BE02B581462C90B6`。开发manifest-snapshot/workspace-gates/resource-base/terminal-margin；保留plan-readonly/stream-sentinels。原before/after/blob、只读支持文件、合同、驱动、案例和划分不变。

开发题已消费，本批是根据旧开发观察提出的自适应后续工程实验，不是新开发集或独立复现。来源为batch-v2八次真实开发修复（原版和旧提示词候选，含所有成功与失败），逐份复制报告/提交/源码并核验哈希。原真实历史失败的宿主自动反馈仍经Intake/Application路由，不冒充用户评分。

保留题此前未做模型评测；沿用稳定EvaluationSetId `expanded-history-04EF7082-sdk-acceptance-v1` 和全局claim `artifacts/evolution-sdk/history/reserved-expanded-validation.claim.json`，不换名字绕过消费。

## 固定结构性候选

原版仍为B90912220FB0开头的原通用方法，**SystemPrompt/method逐字不改**，无Skill资产。新工程实现一个可选的宿主工具执行profile，已在模型调用前完成、固定与离线检查。它不是模型生成的代码，不宣称SDK自行发明或修复了实现。

模型只收到所有旧开发观察与有限菜单，一次真实调用返回 `{executionProfile,hypothesis,sourceTaskIds}`。可建议 `source-validation-v1`，无证据时可返回retain-original；后者停止而不替它选候选。引用须来自旧实际失败。没有新题反馈、保留反馈、第二次请求或格式修复。宿主将有效建议编译为固定能力包：

- ToolPolicy.Target由`tools`变为`tools-source-validation-v1`，工具白名单内容不变。该target是此宿主明确注册的执行实现选择器，未知target拒绝运行。
- CompletionCheck.RequiredChecks保留compiled/task，新增current-source-checked（证明提交的确切代码运行过公开检查，**不**代表公开检查或整题通过）。
- SystemPrompt、ContextPolicy、工具ID、文件范围、任务与独立验收器保持。没有可执行模型脚本。

结构性行为真实执行于工具层和声明/执行双重门禁：

1. 每次实际公开检查将当前代码SHA256、编译结果、公开检查结果、次数、来源、请求号、时间写为宿主凭证。验证前后代码必须相同；不完整/超时不生成通过凭证。
2. 同一代码版本再次验证复用实际结果，不执行额外测试。代码变更使旧凭证不适用。
3. 从第8请求开始，当前代码缺少对应检查凭证时，该请求只声明verify_examples，执行层也阻止其他工具（整请求阶段固定，不能借同一批工具调用绕过）。最终提交阶段优先，允许submit内部做缺失检查。
4. 两次公开检查用完后，所有编辑工具拒绝写入，保持最后被实际检查的代码版本。不会事后回滚成参考答案。
5. submit_source缺少当前凭证时，在同一个两次公开检查池内运行检查。早期检查失败且还有修复/验证时间时返回真实诊断，不冻结；最终阶段或验证池耗尽时允许冻结失败尝试，交独立验收记0，绝不将其标为通过。
6. 原子编辑、语法保护、持久明确提交、封存后独立构建/公开与acceptance检查保持。新增检查不能替代行为正确性。

该profile是**此实验宿主的执行能力**，SDK仍负责不可变整包版本、实际PinnedHarnessSession运行时、统一门槛和CAS激活。通用SDK消费者必须提供相同宿主profile适配器，不能认为拿到bundle本身就会在任意应用自动实现这些约束。只有隔离库可晋级，不部署生产。

## 评测顺序、门槛和预算

先做来源/反馈路由核验、24项历史控制、既有46项工具控制及新增结构约束检查。后者编译并运行小型控制程序，只验证基础设施，不计为真实修复效果。

一次真实建议通过结构/引用/包规则后，在新任务前封存候选、响应、合规记录和版本哈希。SDK引擎重新执行原版四题；封存资产和假设不再改变。仅把原已引用、且在新基线再次实际失败的ID作为本次引擎引用（交集，不能新增引用），无交集停止。若基线全通过，依Quality目标停止，不强行验收。

候选四题使用完全相同模型和上限，只有版本化工具profile与新增凭证检查不同。一个轮次、一次重复，原版开发4+候选开发4，开发门槛通过才执行原版/候选各两道保留，总任务上限12。SDK先原版后候选，单次小样本不承诺统计显著性。

质量仍为二值整题通过0/1，开发平均增幅≥0.05（至少多通过一题），逐题质量及原先通过检查不得退步。候选/原版总耗时≤1.5、报告token≤1.25。保留质量/行为不退步、同样的资源门槛，不额外要求开发增幅；一旦开始即永久claim，不将结果反馈给模型。

模型mimo-v2.6-flash、Anthropic、thinking disabled，无reasoning_effort。每题420秒/12请求；普通输出8192；180秒或第11请求起仅submit，输出256。新profile强制验证请求也输出256。上下文128000。独立build最多2，公开验证最多2（每次内含构建），总执行额度不增加；submit内部检查和显式verify共用同一池。独立最终验收为两组同样固定宿主检查，不成为模型免费工具。因profile增加的验证时间、请求和token全部进入任务度量。

一次建议输出≤4096；HTTP5分钟。总token预算2,000,000，原始Anthropic input+output+cache_read_input+cache_creation_input累计，所有请求需实际usage和终止信号。预生成token单列并从引擎任务预算扣除，FrozenStructuralOptimizer本地重放无模型调用、用量0；即使基线停止也计入预生成。费用单价未知，金额null，事先关闭金额门槛；KnownCost=0不是免费。引擎55分钟、外层65分钟。

通过全部门槛才由SDK CAS激活本批隔离库，核对旧会话仍绑原包，新会话解析到当前profile。失败保留原包且不消耗保留题。源码/二进制/协议、响应、每次代码和验证凭证、持久提交、实际工具声明和执行、统一门槛及激活记录全部审计。上一批否定结果不替换，构造控制的成功不能补成真实正向验收。
