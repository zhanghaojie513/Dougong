# 第二轮开发候选与固定配对

2026-12-07。第二候选在本轮固定八次运行中通过 3/4，原版通过 1/4。四对均提交评分，两次改善、零退化，改善都来自同一道后台作业题。取得初步开发集收益，但尚不能认定稳定改善或跨任务泛化。保留第二候选的冻结版本供后续独立验证，当前不激活、不进入 SDK 扩展。

## 生成与公平性

本轮只生成一个新候选，来自一次独立 Flash / Anthropic / thinking disabled 请求，无工具。材料包含原版 Skill、前一候选、原有十次开发记录和上一轮完整八次配对的执行/失败反馈；不提供会话上下文、历史修复实现、验证任务或最终留出资料。十八次记录全部保留，其中早期一次未提交仍标记为未评分。此前已针对这些开发任务迭代，不能把本轮成绩作为未见任务的证明。

新候选为 1143 UTF-8 字节，原 name/description 不变，没有人工改写。正文缩为原通用段落加三条要求：检查受影响状态及调用入口、原子编辑与声明/工具参数一致性、保留最终验证和提交请求。它仍写了“then build”，但本轮没有独立 build 调用；不能把文字意图当成实际行为。

- 新候选：`F845D1963DDC04F0C361A713E6F6D153969A23019E2F6FC4AE6C20F97A0E2462`
- 对照原版：`2F9C18A83DD2E4C0DE3F0A33BEDD831C6BE8D8CC01B104B56CB56DCEBA64F004`
- 生成材料：`229C3551FB39F428158B29ABBEF0010BC6BB4CEDDD95EF996DFA82734654D198`

候选正文 (`../../artifacts/evolution/20261207-080704-corpus-proposal-r2-3d626568/SKILL.md`)、身份 (`../../artifacts/evolution/20261207-080704-corpus-proposal-r2-3d626568/candidate.json`)、生成材料 (`../../artifacts/evolution/20261207-080704-corpus-proposal-r2-3d626568/evidence.json`)、生成来源/usage (`../../artifacts/evolution/20261207-080704-corpus-proposal-r2-3d626568/provenance.json`)。request/response 完整留存，不保存认证头。

修复运行直接沿用上一轮二进制，RunnerHash 仍为 `1E754B450D19F1A99619EEB9B6A295F0B52D599A98C46BA4F28114DEFAF72BC5`，没有重建或修改 SDK、工具、提示、提交协议、任务、模型与预算。每次 180 秒、12 请求/轮、8192 输出上限、两次构建和两次公开验收上限；Flash / Anthropic / thinking disabled。生成器自己的 2048 输出上限只用于生成 Skill，不属于修复对照配置。

事先固定两题各两轮、两版各一次，共八次；每题按 AB/BA 顺序，新工作区与新会话，没有根据中途结果改写或追加运行。原版也重新运行，没有用上一轮原版成绩替代本轮对照。两轮结果不合并估算成功率。

## 八次结果

| 任务 / 轮次 | 版本 | 请求 | 模型阶段秒数 | 最终结果 |
|---|---|---:|---:|---|
| shell-home / 1 | 原版 | 7 | 48.78 | 8/9，named-home 失败 |
| shell-home / 1 | 第二候选 | 12 | 68.65 | 8/9，同项失败 |
| shell-home / 2 | 第二候选 | 7 | 30.56 | 9/9 |
| shell-home / 2 | 原版 | 8 | 37.91 | 9/9 |
| job-retention / 1 | 原版 | 12 | 52.90 | 4/7，三个未读/消费案例失败 |
| job-retention / 1 | 第二候选 | 12 | 69.78 | 7/7 |
| job-retention / 2 | 第二候选 | 12 | 152.29 | 7/7 |
| job-retention / 2 | 原版 | 12 | 84.99 | 6/7，consumed-zero-pruned 失败 |

| 版本 | 尝试 | 可评分 | 通过 | 失败 | 未评分 | 请求 | 模型阶段总秒数 |
|---|---:|---:|---:|---:|---:|---:|---:|
| 原版 | 4 | 4 | 1 | 3 | 0 | 39 | 224.59 |
| 第二候选 | 4 | 4 | 3 | 1 | 0 | 43 | 321.27 |

四对为两改善、一对共同通过、一对共同失败，零退化。请求和耗时仍高于原版，不能宣称效率提高。两次改善来自一题的重复运行，不是两项独立任务上的改善；样本很小，没有统计显著性结论。

## 纪律仍未可靠落实

结果改善不代表候选已经稳定遵守工作流。候选存在以下实际轨迹：

- 目录题两轮都在编辑前调用了一次公开验收，验证的是宿主已知失败的原始哈希，共消耗两次反馈额度；原版没有此类调用。
- 作业题第一轮完全没有调用公开验收，第 12 请求直接提交。宿主最终 7/7 说明修复通过了有限案例，不能说模型已验证最终版本。
- 作业题第二轮在第 4 请求一次声明多次 replace_lines，复用同一源哈希；首个写入后五次旧哈希被拒绝。第 9 请求又将 apply_edits.edits 作为字符串传入而被拒绝。最后修复虽然通过宿主 7/7，最终哈希仍没有公开验收记录。
- 目录题第一轮也曾在 edits 中加入不接受的 end_line_note 参数，被 schema 正确拒绝。候选累计八次拒绝：五次旧哈希、两次参数/schema、一次语法；原版本轮没有拒绝。

本轮旧哈希问题属于模型把依赖编辑拆成共享快照的多个调用，工具正确拒绝过期写入；不能据此报告原子编辑器损坏，也没有放宽哈希校验。精确文本编辑未调用，不能把结果解释为文本匹配失配再次出现。

两版 read_file 都是 22 次，候选 search_source 为 23 次、原版 15 次；候选编辑尝试 17 次、原版 6 次。候选两次目录题最终哈希均有公开验收通过，作业题两次最终哈希均未验证；原版最终哈希验证 3/4、公开通过 2/4。只看到得分收益，未看到验证纪律或预算效率可靠改善。

## 检查、决定和下一步

本轮适配器检查 53/53、候选身份/顺序/变更拒绝检查 10/10、分析器负向检查 7/7，历史旧版/修复版控制全部符合预期。没有重建，因此不把上一轮自检再次计为本轮新测试。

完整初始请求（包含工具 schema）同题一致，各次 model-profile 除 SkillHash 外一致。实际 SkillTool 返回内容与相应冻结正文一致；源码哈希、提交回执、最后 submit_source 独立调用及宿主重建副本一致，提交后没有额外模型调用。82 次修复请求均 HTTP 200、显式 disabled、有终止信号，未见 thinking 事件。生成另用一次请求。没有基础设施/未提交样本。

请求未出现保留任务 ID、目标文件或特有案例标识，文档/日志未检出密钥模式；这只是标识和模式核查，不能当成所有信息泄漏的证明。验证与最终留出未调用。未激活候选、改动 API/版本、提交或发布。

决定：冻结第二候选，作为后续有限验证的候选；当前继续保留原版。下一步如获继续指令，应先确定独立验证的固定方案，再评测冻结候选，不再根据开发分数继续挑候选或修改预算。最终留出继续保留。本轮不自动启动验证。

证据：完整报告 (`../../artifacts/evolution/20261207-080751-corpus-paired-67a021a2/report.json`)、配对分析 (`../../artifacts/evolution/20261207-080751-corpus-paired-67a021a2/paired-analysis.json`)、逐步执行分析 (`../../artifacts/evolution/20261207-080751-corpus-paired-67a021a2/workflow-analysis.json`)、边界核查 (`../../artifacts/evolution/20261207-080751-corpus-paired-67a021a2/boundary-audit.json`)、负向检查 (`../../artifacts/evolution/20261207-080751-corpus-paired-67a021a2/analysis-negative-checks.json`)。运行程序集、实验代码和分析代码均留有快照。

复核不调用模型：

```bash
python3 spike/Dougong.Evolution.Experiment/corpus/analyze_pairs.py artifacts/evolution/20261207-080751-corpus-paired-67a021a2
python3 spike/Dougong.Evolution.Experiment/corpus/analyze_workflow.py artifacts/evolution/20261207-080751-corpus-paired-67a021a2
python3 spike/Dougong.Evolution.Experiment/corpus/audit_development_boundary.py artifacts/evolution/20261207-080751-corpus-paired-67a021a2
python3 spike/Dougong.Evolution.Experiment/corpus/check_pairs_analysis.py artifacts/evolution/20261207-080751-corpus-paired-67a021a2
```
