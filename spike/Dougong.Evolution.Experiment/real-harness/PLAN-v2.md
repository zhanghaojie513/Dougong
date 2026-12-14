# 真实 Auto Harness batch-v2（首个提供方调用前冻结）

本批由用户在 batch-v1 的否定结果后明确授权。保留 batch-v1 原始产物、claim、隔离库和 NoImprovement 结论。不是补跑或替换上一轮。本批目录 `artifacts/auto-harness-real/batch-v2`，独立一次性 `batch-v2.claim.json`；不删除claim或重启绕过。

场景及来源仍为固定真实历史回归修复：开发 manifest-snapshot、workspace-gates、resource-base、terminal-margin；保留 plan-readonly、stream-sentinels。catalog SHA256 `04EF70826E743F7CC80A5F3E7FFFA1E180BAF77A7DA05388BE02B581462C90B6`，Git before/after/blob、支持文件、合同、驱动和案例保持。开发题已消费且本批是看到上一轮开发失败后的自适应新研究，不能宣称新开发集或独立复现。

步骤：

1. 先核验真实旧反馈来源及Intake应用路径、24项历史控制和46项工具控制。原反馈为真实 Completed/独立验收失败的宿主自动评价，不冒充用户反馈。
2. 从 batch-v1 的**开发失败**读取合同、原宿主检查、度量和最多4096字符反馈，复制并核验提交源码哈希，记录来源文件哈希。禁止读取保留题模型结果；保留集全局claim须不存在。
3. 在所有新任务运行前，真实模型仅调用一次，生成 `{method,hypothesis,sourceTaskIds}`。不再要求模型重写整包；宿主只替换 SystemPrompt/method，其他资产从原包逐字保留。这是生成接口变更，不能推断上一轮的具体拒绝原因。没有手写候选、默认候选、格式修复请求或第二次生成。
4. 保存实际响应、解析方案，检查精确JSON字段、非空有界方法和假设、引用来自旧开发失败、方法不含任务ID，再由实际BundleStore导入完成包结构校验，并拒绝内容不变的候选。合规结果、版本哈希在新题执行前封存；语义通用性仍依赖模型约束和后续独立验收，不能把结构合规当正确。
5. SDK HarnessEvolutionEngine重新运行原版四道开发题；只将已封存候选交给引擎，不根据新反馈改写。引擎仍要求候选引用属于**本批新基线失败**。若基线已全通过、执行不完整或引用不再匹配，按引擎规则停止，不降低门槛强行执行。否则候选四题以完全相同模型/工具/预算执行，形成新的同配置开发配对。
6. 开发门槛通过才对原版和候选各执行两道保留题；沿用原稳定EvaluationSetId `expanded-history-04EF7082-sdk-acceptance-v1` 和全局 `artifacts/evolution-sdk/history/reserved-expanded-validation.claim.json`。开始保留验收即永久占用，不换名重试，不将结果回流生成。
7. 全部门槛通过，SDK CAS晋级本批隔离库；验证旧会话绑定原包，新会话采用当前包。失败保留原包。无生产配置变更、发布、提交或推送。

初始包仍为原通用修复方法（不削弱基线），SystemPrompt-only，无Skill资产。PinnedHarnessSession.CreateRuntime实际装配128000上下文/8192输出，八个固定工具 read_file/search_source/replace_lines/replace_text/build/verify_examples/apply_edits/submit_source，必需完成检查 compiled/task。

模型 mimo-v2.6-flash / Anthropic / thinking disabled，无reasoning_effort。任务最多420秒、12请求/轮；普通输出8192；180秒或第11请求起只可submit_source、输出256；build与公开验证各两次。原子编辑、语法保护、真实明确持久提交、独立封存构建/验收保持一致；不伪造原生Completed。源码与合同禁止手工修补。

优化目标 Quality，二值整题通过0/1。单轮、一次重复，最多12次真实任务（原版开发4+候选开发4+原版/候选保留各2）及额外一次真实候选生成。SDK原版开发先执行，候选开发随后执行；单次重复不足以证明统计显著性。

开发平均质量增幅至少0.05（本样本至少新增通过一题），逐题质量及原先通过检查不得退步；总耗时≤原版1.5倍、报告token≤原版1.25倍。保留验收质量/行为不退步且资源门槛同样适用，不再强求开发增幅。两题保留结果只能作为本批有限证据，不能宣称广泛泛化。

总token预算2,000,000，原始HTTP Anthropic input+output+cache_read_input+cache_creation_input累计。先生成的token单独入账，从引擎任务预算扣除；FrozenPromptOptimizer本地返回既有候选不产生模型调用，用量0。最终总量=生成实测token+引擎任务token，即使基线全通过不调用优化器，也必须计入预生成用量。所有请求需成功终止和实际usage；缺失为unknown，不以0代替。金额价格未知，金额null，预先明确关闭金额门槛，不能把KnownCost=0解释成免费。

引擎55分钟，命令外层65分钟；每次生成最多4096输出，HTTP5分钟。达到门槛前不强行开启保留题；取消、拒绝和无改善也作为本批结果，不改变规则再跑。

调用前保存plan.json、来源哈希、PLAN-v2、runner/SDK/Agent/Ai实际二进制及相关代码快照。候选响应与合规证明留档，SDK拒绝日志含固定规则ID。批后只读审计实际配置、提交记录与源码哈希、配对检查与资源门槛、保留claim和激活/会话绑定。已有构造测试不计为本批真实效果。
