# SDK 自主优化验收

`Program.cs` 是实际 Agent 宿主。输入来自本机发布包或 Release 构建产生的 XML 文档。宿主负责选择任务、冻结输入、实现工具、授权可直接交付的数据、分配预算和独立评分。SDK 在开发失败出现后调用模型诊断并生成策略。示例没有预先构造候选 Bundle。

## 如何复核现有证据

从仓库根目录执行下列命令，不调用模型。审计需要保留本机 artifacts 目录。

```sh
python3 samples/auto-harness-live/audit.py release-v1
python3 samples/auto-harness-live/audit.py api-v1
dotnet run --project samples/auto-harness-live -c Release -- docs-check
```

Python 审计直接从归档或 XML 重建预期数据，核对实际输出、调用、用量、分组门槛、包摘要和激活版本。XML 解析与 XDocument.Load 一样忽略元素之间纯空白节点。docs-check 依赖 Acp、HostProtocol、Hosting、Evolution 的 Release XML。首次归档批次直接读取 artifacts/final，第二批在运行前复制独立输入。

实际运行入口为 `run` 和 `docs-run`，需要环境变量 DOUGONG_PROVIDER_BASE、DOUGONG_PROVIDER_PROTOCOL、DOUGONG_PROVIDER_MODEL、DOUGONG_PROVIDER_KEY，并会消耗真实额度。模型为 mimo-v2.6-flash，Anthropic 协议，关闭 thinking。两批均有独占运行标记，重复运行会拒绝覆盖。不要删除标记或将已看过的保留任务改名重跑。

## 2026-12-14 验收

- 第一批 release-v1 使用 Agent、Ai、Kernel、Mcp 的实际 NuGet 包。模型提出了输出转交、首工具约束和重复调用限制，并自行把候选输出上限降到 4096。开发集 0/2 到 1/2，保留集的 Mcp 来源检查退步，门槛拒绝，未交付。保留全部 23645 token 的记录。该批之后宿主将合法参数写进工具 schema，SDK 固定输出上限、加入授权结果回执。第一批不用于宣称同额度收益。
- 独立批次 api-v1 使用四个不同类型的 XML 成员索引。主请求上限均为 8192，每任务最多 12 次请求、420 秒，活动上限 60 分钟和 300 万 token。一次生成、每个任务每组一次。开发质量至少提高 0.05，按项禁止退步，耗时比不超过 1.5，token 比不超过 1.25。按 PLAN 记录实际用量，未估算货币成本。
- 开发任务为 AcpSession 和 ToolCallItem。模型引用 ToolCallItem 的真实失败，发现来源正确但最终 JSON 和完整性检查失败，自主选择 read_api_index 直接交付和简短确认。保留任务 KernelAgentHost 和 SkillVersion 未提供给优化器。
- 两组均由 1/2 到 2/2，无检查退步。原版四任务 66.58 秒、13555 token，候选四任务 18.44 秒、1985 token。生成另计 2315 token，共 17855。只说明这组无损导出任务的一次实测。
- 结果位于 artifacts/auto-harness-sdk/api-v1。内层评测器以 CandidateOnly 运行，Evaluation.Outcome 为 ValidatedCandidate。外层 AutoHarness 在校验交付包后用原修订号原子激活，Activation.Revision 为 2。新会话 post-activation 已绑定候选。产品环境未变更。
- 独立消费项目在 artifacts/auto-harness-sdk/sdk-check，仅引用本地 NuGet 包，校验 SDK 程序集摘要、harness.zip 回执和策略版本，在另一空库导入绑定。验证日志为 verification.log。

## 冻结策略的跨业务验收

`transfer-prepare` 从 USGS、Frankfurter 和 Nager.Date 取公开数据。`transfer-run` 以地震数据为开发任务，汇率与排班为独立保留业务。首轮原版开发 2/2，提前结束，保留输入未送入模型。

`transfer-verify <原始优化运行 ID>` 从同一版本库加载已通过的原版和候选，在尚未使用的业务上做一次冻结配对。两组通过相同的 read_api_index 工具接口读取实际 API 返回数据。域内要求候选全部通过、逐检查无退步，耗时比至多 1.5，token 比至多 1.25。开发和保留域要求互斥。验证使用已冻结的业务标签、内容哈希和原始策略，宿主负责业务标签的真实性。

2026-12-15，父运行 2eb9a18149114d10b09da45740800e40，迁移运行 a92e179c3b1349fdb7a02fd820589604。原版与候选在汇率业务均通过 2/2，节假日排班从 1/2 到 2/2。原版 6832 token，候选 1907 token。每题每组一次，范围为跨业务 JSON 无损导出。已有本机记录可用 `python3 samples/auto-harness-live/audit_transfer.py` 对原始输入独立复核。

## 持续运行

`monitor <服务目录> <bundle 名>` 在前台轮询，`monitor-once` 用于单次处理。宿主提供同一目录下 store 中的活动 Bundle、已绑定会话和 fetch_dataset 工具，沿用前述模型环境配置。生产接入也可直接在宿主调用 ContinuousAutoHarness.RecordAsync 和 RunAsync，按业务实现评测器与样本提供函数。SDK 仅对本监督器晋级或经完整评测记录显式接管的版本自动回滚。

示例以可信宿主评分为输入。将经授权可用于评测的原始 JSON 放在 datasets 和 reserve 两个目录，文件名为大写 SHA-256 加 .json。将完成的评分原子移动到 health 目录，文件名为请求 ID 加 .json。字段为 SessionId、Id（32 位无连字符 GUID）、Passed、EvidenceId 和 DatasetHash。仅按已绑定的当前修订采纳。进程保留 processed 和 claimed 供审计。宿主运维负责目录访问权限和归档。

每 30 秒检查最近 10 个请求，失败至少 3 个时，使用当前窗口和两个一次性保留输入执行新计划。发布后相同阈值触发 CAS 回滚。重启时已中断的窗口会被消费，等待新窗口。仅在提供真实评分和新验证输入时触发付费优化。生产部署应由宿主的进程管理器托管。

## SDK 源码与草稿 PR

`SdkSourceCampaign` 接收固定 Git 提交、允许的源码路径、宿主失败证据和预先声明的检查。模型给出精确文本锚点。宿主定位、构造差异、在两个克隆运行检查，要求原版复现失败且候选全部通过。运行环境需由宿主提供隔离，尤其是执行生成代码时。可注入 ISdkPatchDelivery 接口实现代码审阅流程。

本仓库案例以 HarnessEvidenceRegressionTests 的原始失败日志作为输入，保存到 artifacts/auto-harness-sdk/trace-regression.log。source-check 加本地固定提交仅生成和验证。source-draft 再接受预期远端 main 提交，调用 git 和已登录的 gh 生成独立分支并创建草稿。交付会把已授权本地固定提交及通过验证的补丁一起送审。远端基线改变时停止，重试可用同一份验证结果调用 DeliverAsync。模型无法选择仓库、分支、命令或审阅正文。

## 生成协议与持续运行验收（2026-12-15）

SdkSourceCampaign 最多调用模型 3 次，累计检查实际用量。每次原始响应和拒绝原因都写入独立 generation 目录。参数必须经过工具 schema、证据 ID、路径和唯一锚点校验。无效调用不会写入候选。有效候选若编译或检查失败，宿主返回真实日志，模型重新对原始固定代码给出完整修改。服务端声明 propose_edits，纠正消息保留工具调用 ID 和结果内容。

原故障的具体原因是生成器引用测试方法名，而可接受的证据 ID 是 trace。另一次纠正请求缺少协议所需的 tool_call_id。两项都已有针对性测试。最初仅显示笼统校验错误，现已保存具体字段原因。生成器同时接收实际测试代码，以便理解默认序列化字段大小写。

固定基线 665e5e31125c29d1317f20ad482f831e63547e32 上，模型生成 B80DDB862E13D3E40A416F4138DDE882E0F40AB60A559454DE8BFAB1C68D9C99 补丁。独立克隆复现 5 个回归失败，候选修复 5/5，扩展类型检查从 1/4 到 4/4，候选全套 162 项通过。该次生成消耗 4711 token，先前失败尝试各自保留。最后代码使用模型生成的完整文件，新增编排测试另行执行。

交付程序已创建[草稿 PR #28](https://github.com/zhanghaojie513/Dougong/pull/28)。source-deliver 接受既有验证目录和预期远端提交，可在网络恢复后重试交付，复用验证产物。生成记录、验证结果、远端分支及补丁哈希分别保存于 artifacts/auto-harness-sdk/patches。

continuous-accept 提供可重复审计的本机阶段，按 prepare、evolve、adopt、healthy、fault、rollback、restart 顺序各以独立进程运行。prepare 以原 API 文档运行中真实提交的两个请求和绑定重建原始服务检查点，另取两份新保留数据。evolve 真正触发自主优化，本次开发原版已经 2/2，判定 NoImprovement，消费该窗口。该结果和验证输入均保留。

adopt 从先前已验证的版本及其完整评测日志建立独立服务检查点，由 TrackValidatedActivationAsync 明确接管监控。healthy 用真实模型完成两个数据导出并独立评分。fault 明确注入两次数据源错误，宿主评分失败。下一独立进程执行 rollback，活动修订由 2 回到原版，修订号为 3。再次启动进入 Monitoring，已有会话仍绑定修订 2。这是本机独立实例的验收，生产环境接入仍需要宿主提供真实服务目录和评分。故障注入只用于回滚验收。

已有本机证据可执行 audit_continuous.py 核对补丁检查、真实服务输出、用量、故障、版本和会话绑定。目录为 artifacts/auto-harness-sdk/continuous-v1。命令执行的每个生成和服务请求都使用原来的 8192 输出、12 请求和 420 秒边界。

## 仓库修复任务的离线准备检查

宿主可在冻结的 RepositoryRepairBatch 中提供 Semantics。Model 记录编码器和版本，Vectors 的键由 RepositorySemanticIndex.Key 对完整问题或经验摘要生成。同一批次必须使用同一编码器，覆盖所有输入。未提供向量时沿用既有检索。示例 upstream/embed.swift 在 macOS 本机生成英语句向量，SDK 直接读取清单，无需 Swift。retrieval.json 记录候选得分和静态调用边，实际投影以 projection.json 为准。调用图最多扩展两层、两个额外声明，支持局部直接调用及部分静态导入，不覆盖动态分派。

SdkPatchValidationPlan.PreflightChecks 接受由宿主声明的有界命令，按顺序在独立副本执行，全部成功后才为候选评分。示例分别检查变更文件的 Python 语法和独立正常输入。Git 副本不提供操作系统沙箱，运行不可信代码时需要宿主提供隔离。正式评分和预检不能共享可写状态。

在发送模型请求前可运行以下命令。最后一个参数限制读取的任务数，按清单顺序处理，不调用模型、执行检查命令或创建尝试记录。该命令验证两个版本的提示与工具参数能生成，无法判断定位是否正确。

```sh
dotnet run --project samples/auto-harness-live -c Release -- repository-ready "$BATCH" "$APPROVED_SHA256" "$COUNT"
```

HttpClientChatClient.StreamIdleTimeout 控制接收响应头后等待完整 SSE 负载的时间，默认五分钟。调用方总时限仍生效。interruption.json 可区分 HTTP、传输、空闲超时和取消，记录耗时和已收到的负载数，不保存正文。未发送请求的定位异常另记为 preparation-failure.json。
