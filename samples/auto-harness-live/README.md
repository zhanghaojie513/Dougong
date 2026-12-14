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
