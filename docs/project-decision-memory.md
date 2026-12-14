# 项目决策记忆

自 `0.2.0-alpha.3` 起， `Dougong.Agent` 提供项目决策记忆。宿主可以记录用户确认的决定及其依据，也可以接收 Agent 提议的候选，供用户审核。

## 保存与读取

```csharp
await using var decisions = await ProjectDecisionMemoryStore.OpenAsync("decisions.jsonl");
var candidate = await decisions.SaveAsync(
    workspace, "desktop-transport", expectedRevision: 0,
    title: "桌面端通信", decision: "采用 stdio", rationale: "桌面端使用独立引擎进程",
    source: new DecisionMemorySource("session:session-id@42", "用户确认采用 stdio 通信。"));

await decisions.SetStateAsync(workspace, candidate.DecisionId, candidate.Revision,
    MemoryArtifactState.Enabled, actor: "user");
var recall = await decisions.SearchAsync(workspace, "通信方案", maxResults: 5, maxChars: 6000);
var history = await decisions.GetHistoryAsync(workspace, candidate.DecisionId);
```

`SaveAsync` 默认生成候选。宿主在已有明确用户批准时，可以传入 `approvedBy`，以一个提交保存并启用内容。`SetStateAsync` 审核的是精确的最新候选，也可以停用整个决策。

每次内容或状态变化都会追加一条修订。修改操作需要最新的 `expectedRevision`，过期写入会失败。候选修订不会遮蔽旧的有效决策；批准后检索选择新版本，停用后不再召回。`GetHistoryAsync` 保留每个版本的来源、原文摘录和状态。

## 来源与检索

来源包含调用方提供的位置引用、原文摘录和可选核验时间。引用可以指向会话记录序号或文档行号。SDK 保留当时的证据快照，核验时间由宿主在实际核对后提供。

检索使用确定性的词语匹配和中文相邻字匹配，只返回本工作区当前有效的决策，并限制结果数与总字符数。命中带精确修订号及来源引用，完整原文通过精确读取获得。无命中时返回空集合。宿主应将召回内容当作历史资料，并根据当前文件和用户指令核实。

通过正常 dispatcher 注册三个工具即可供 Agent 使用。

```csharp
dispatcher.Register(new ProjectDecisionMemoryTool(decisions, workspace, "search"));
dispatcher.Register(new ProjectDecisionMemoryTool(decisions, workspace, "read"));
dispatcher.Register(new ProjectDecisionMemoryTool(decisions, workspace, "propose"));
```

`read` 可以指定精确修订号，并返回当前有效修订号。`propose` 只生成候选，启用由宿主审核入口完成。工具的工作区由宿主绑定。

## 持久化与验证

存储持有单写者租约，并发更新在同一锁内检查修订号。写入后刷新文件，再更新内存视图。失败写入尝试回滚尾部并将实例置为故障状态，后续操作需要重新打开。

重开时丢弃没有行终止符的尾部记录，拒绝损坏的已提交记录。内容摘要覆盖决策、来源、修订和生命周期字段，用于发现记录损坏。该摘要不提供身份认证。

```bash
dotnet run --project spike/Dougong.Agent.Comparison -c Release -- project-memory
```
