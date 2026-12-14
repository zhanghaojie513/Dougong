# 结构化任务交接

`0.2.0-alpha.4` 的 `Dougong.Agent` 提供任务交接草稿、不可变修订、工作区快照及接续前复核。交接独立于项目决策记忆，决策通过 ID 与精确修订号关联。

## 生成、审阅与确认

```csharp
await using var handoffs = await TaskHandoffStore.OpenAsync("handoffs.jsonl");
var content = await TaskHandoffDraftBuilder.FromSessionFileAsync(sessionId, sessionJsonlPath);
var snapshot = await TaskHandoffWorkspace.CaptureAsync(workspace);
var draft = await handoffs.SaveDraftAsync(workspace, "parser-handoff", 0, content, snapshot);

// 由宿主展示并收集用户审阅结果。完成条件、下一步不会由草稿生成器猜测。
var reviewed = draft.Content with
{
    CompletionCriteria = ["构建与测试通过"],
    RemainingWork = ["运行测试"],
    NextStep = "读取 src/Parser.cs，然后运行尚未执行的测试。",
    ReferencedFiles = ["src/Parser.cs"],
};
var baseline = await TaskHandoffWorkspace.CaptureAsync(workspace, reviewed.ReferencedFiles);
var committed = await handoffs.CommitAsync(workspace, draft.HandoffId, draft.Revision,
    reviewed, baseline, actor: "user");
```

草稿生成器读取已提交的会话记录，保留最近用户输入和助手结论的序号引用。能够识别的构建/测试 shell 调用，仅在工具成功返回并带有实际退出码时标记历史通过或失败；无终态的执行标记待核实。助手文字声称“测试通过”不会替代工具证据。

确认要求完成条件、下一步和来源；通过或失败的检查必须附证据。SDK 验证字段和修订号，宿主负责核对来源与实际会话是否一致，不能将任意调用方传来的证据当作已核实。桌面端适配器执行此核对。

## 接续前复核

```csharp
var exact = await handoffs.ReadAsync(workspace, committed.HandoffId, committed.Revision);
var report = await TaskHandoffContinuation.InspectAsync(exact!, decisions);
// 显示 report.Differences、Warnings，收集用户确认。
// 创建新会话前重新 InspectAsync，比对 ReviewToken；发生变化需重新审阅。
var input = report.ResumePrompt;
```

宿主为新会话提交 `ResumePrompt` 作为首条输入，再走正常 Agent 工具、工作区规则及审批流程。原会话历史不必装入新会话。SDK 不创建宿主会话、不执行历史命令，也不代替用户确认差异。

复核读取 Git HEAD、分支、工作区状态，比较已记录文件内容摘要，并检查关联决策的精确修订和当前状态。即使 Git 状态仍为同一个 `M`，文件内容变化也会改变复核凭据。凭据不含采集时间，稳定状态可重复校验。它表示复核时的状态，无法保证之后文件永不变化；Agent 执行前仍应读取当前文件。

非 Git 工作区、Git 不可用、超出文件大小/数量预算或符号链接等不完整检查会显示待核实提示。默认最多 100 个文件、每文件 4 MiB；不扫描 `.git`、不穿越目录符号链接。干净且未显式引用的文件不属于快照范围。

## 存储与验证

每次保存追加修订，写入检查最新修订号与工作区；草稿不可接续。精确读取不自动替换成最新版本。确认后的旧修订保持可读，新草稿不会修改旧内容。摘要用于发现损坏，不提供签名或身份认证。JSONL 使用单写者租约、持久刷新和尾部恢复，与项目决策记忆共用内部存储实现，各自使用独立日志。

交接正文限制 64 KiB，快照限制 128 KiB，接续输入限制 96 KiB。来源摘录是历史资料，不授予权限。历史通过不表示新会话已经重跑。

```bash
dotnet run --project spike/Dougong.Agent.Comparison -c Release -- task-handoff
dotnet run --project spike/Dougong.Agent.Comparison -c Release -- project-memory
```
