# 可执行 Harness 闭环与截断提交验证（2026-12-11）

SDK 已连接：固定源码 → 开发反馈生成实际代码 → 双 clone 补丁验证 → 内容寻址可执行包 → 独立行为评测 → 原质量／逐检查／资源门槛 → 一次性保留验收 → 本地 Package 与 PR 草稿材料交付。125 项测试通过，包含真实 worker 编译与运行、完整开发／保留／交付路径、回归拒绝、包篡改、预算边界和交付中断恢复。

**本轮真实结果没有晋级。** 正式新批次基线 4/4，通过全部独立检查，SDK 因没有开发失败而未调用生成器、未运行候选、未消耗保留集。另一份独立集成验证使用真实旧截断记录、模型生成的恢复代码和新模型调用，成功取得持久提交；这不是新的修复质量、保留验收或稳定收益证据。

## 1. 新真实任务批次

目录：`artifacts/auto-harness-executable/batch-1/20261211-071416-run`。

- manifest-snapshot、workspace-gates、resource-base、terminal-margin：四题全部完成并通过。
- 29 次真实 HTTP 请求，精确用量 378290 tokens。
- 结果 `NotDelivered / NoImprovement`，轮次 0，候选为空，隔离库保持 Revision1。
- 保留题未执行，保留集未 claim。没有制造失败来强制触发候选或验收。
- 本批实际运行的源码与 DLL 在自己的 `runner-source/` 中冻结；后续生成器修复和交付证据完善没有替换这份运行结果。

门槛保持：开发质量增益 0.05、耗时比不超过 1.5、token 比不超过 1.25；逐任务质量及原通过检查不得退步。每题 420 秒、总共享 12 请求、2 构建、2 公开检查。总 token 上限 3m，预留 5000 给单独的集成回放，不扩大预算。货币定价仍未知，沿用已有 PLAN 计量，不虚构费用。

源码基线 worker 表达旧“停止后不请求提交续行”的行为；新框架通过包哈希实际选择执行代码。任务仍使用原始历史缺陷和原宿主验收器，没有把“已提交”替代 compiled/task 质量检查。

## 2. 截断恢复 proof-1：保留失败

目录：`artifacts/auto-harness-executable/recovery-proof-1`。

一次 Pro 生成，1900 tokens。模型自行生成 unified diff，但 hunk 声明的行数与内容不一致，`git apply --numstat` 拒绝。原版构建通过、预声明回归退出 1；候选未应用或执行。未生成提交、未晋级。

没有手工调整行数或修补这份响应。后续通过结构化文件内容生成解决格式所有权：模型输出实际代码，SDK 从固定原文和新内容确定性生成 diff，路径与 hunk 坐标由宿主掌握。此变更单独冻结到 proof-2。

## 3. 截断恢复 proof-2：真实集成通过

目录：`artifacts/auto-harness-executable/recovery-proof-2`。

使用真实 v6 开发轨迹：`batch-v6/20261210-075945-run-e03c52ec/trials/817361e1a4f641c1b29941eb81a3fe24`。已核对 max_tokens 最终信号、原生 Completed、无提交、当前代码哈希及原剩余时间。没有读取保留题。

1. Pro 一次生成可执行 `Policy.cs` 新内容，1919 tokens；SDK 生成规范 diff，未人工编辑代码。
2. 固定提交双 clone：两侧构建成功；原版回归退出 1、候选退出 0，结果 ReviewReady。
3. 两侧分别生成并校验 DLL ZIP；实际执行原版返回停止、候选返回续行。
4. 将旧真实截断响应回放到 Agent，再由新候选 worker 决定是否续行。新 Flash 实际调用 submit_source，经过现有工具派发、精确代码哈希和持久化提交路径。
5. 新增 1 次真实模型调用，471 tokens；累计逻辑请求 4/12；原耗时加续行 296.5500362/420 秒；提交前后代码字节一致。

候选包：`packages/8AFB62DE986A1FD027242D6C4D9212E9AEBF9C7BFB2E4E7C93130D11A9FDD7BA.zip`。

这个包是模型生成、已编译并真实消费的**开发候选**。它没有经过新的独立保留验收，未被标为正式交付接受，未激活到真实主库。worker 的起点是从旧失败中提取的最小策略，不是宣称自动发现了当前 SDK 的未知缺陷。恢复提交不代表旧代码已修复，也未更改原 v6 的失败结果。

## 4. SDK 交付与验证

- `ExecutableHarnessCampaign` 将生成、补丁检查、候选包、行为评测和交付连接起来；同 ID 绑定固定计划，已结束批次不重跑，评测中断保留原结果，DeliveryPending 仅重试交付。
- `HarnessExtensionPackages` 包含入口、依赖、文件与包哈希；`ExecutionExtension` 资产引用包哈希，作为整包版本的一部分。
- worker 只请求 submission continuation，实际权限、代码冻结、预算、提交凭证及质量判定由宿主保持。当前契约不是任意工具或上下文插件的完整通用 ABI。
- `LocalHarnessChangeDelivery` 仅在引擎行为验收通过后生成可消费包、整包配置、规范补丁、构建日志、完整评测 journal、验收材料和 PR 草稿。测试验证了该完整分支和交付恢复；本轮真实新批次未满足触发条件。
- 没有创建远程 PR、push、合并或发布 NuGet。远程制品／PR 服务可实现 `IHarnessChangeDelivery`，不把本地草稿报告成实际 PR。
- `bash scripts/check-evolution.sh` 完整通过：125/125 测试、四个示例、SDK 本地 pack/API 检查、无项目引用与新缓存的 NuGet 消费，且消费端使用既有已打包 Agent。
- 已打包 `artifacts/evolution-sdk/Dougong.Evolution.0.2.0-alpha.5.nupkg`，未发布或调整版本号。

## 5. 独立只读复核

```bash
python3 spike/Dougong.Evolution.Experiment/executable-harness/audit.py \
  artifacts/auto-harness-executable/batch-1/20261211-071416-run \
  artifacts/auto-harness-executable/recovery-proof-1 \
  artifacts/auto-harness-executable/recovery-proof-2
```

已通过。脚本从原始 transport 复算所有 HTTP 用量，核对 4 道基线、无候选／无保留消费、原隔离库版本、双 clone 退出码、规范 diff 与包内各文件哈希、真实提交凭证和原请求／时间预算。不会调用模型或补跑任务。

下一阶段缺的是独立、当前、能区分原版与新恢复策略的真实失败及保护样本，才能进行有意义的候选配对与保留验收。不能把这次旧轨迹的开发回放改名作为新保留题，也不能为了触发晋级降低门槛或替换完美基线。
