# 独立历史长任务场景

此目录增加四个未出现在 `submission-batch-1` 采集中的历史修复场景。不是旧题重命名，不重复模型尝试，不改变输出额度以制造截断。

| 场景 | 真实修复提交 | 组件／被修复文件 |
| --- | --- | --- |
| http-empty | `54f982f` | Ai／HttpClientChatClient.cs |
| failure-priority | `e9778d8` | Ai／UsageFailureClassifier.cs |
| restored-results | `f466e5a` | Agent／LoopAgentRuntime.cs |
| activation-budget | `ec59191` | Kernel／DougongKernel.cs |

`catalog.json` 固定相邻 before/after 提交、Git blob、源文件与依赖哈希、检查驱动哈希、公开／独立检查名称及修复前失败清单。依赖为真实历史源码；HTTP 检查使用宿主固定内存响应，会话恢复检查实际调用旧版本 Agent runtime，插件检查实际运行内核生命周期。它们是行为验收驱动，不模拟模型截断失败。

四道采集题在模型运行前全部完成修复前后对照：公开／独立检查各一组、两版代码，共 16 组。必须准确匹配旧版缺陷且修复版通过，构建失败、验收器崩溃或不稳定超时不能冒充回归。

开发采集分组为前两题，冻结验证分组为后两题。每题仅采集一次，顺序在观察结果前固定。两道原全局保留题沿用 `corpus-next` 的完整来源和驱动哈希，不进入采集，也不因为增加场景而重置其一次性消费状态。

运行入口：

```bash
# 零模型调用：校验来源、四题历史对照、固定可执行补丁与包
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- live-diversity-check

# 真实模型：独立批次，重复执行会被 run.claim 拒绝
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- live-diversity-run

# 原证据核验与中断／交付状态恢复；不重跑采集或已认领的评测
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- live-diversity-resume
```

提供方配置仍由环境提供，不把密钥写入文件。模型固定 Flash／Anthropic、thinking disabled；每题 420 秒、12 请求、主输出 8192，提交阶段 256，公开检查两次。沿用原质量和资源门槛、共享总预算、提交链和完整分项用量核验。

批次只写入 `artifacts/auto-harness-live/submission-batch-2/`。双方分组都取得合格自然截断失败和正常保护后才冻结并自动配对。之后依次为一次性验证、原保留验收、包及本地 PR 草稿交付、隔离库 CAS 晋级。样本不足时不调用评测器，任务结束后没有常驻付费进程。
