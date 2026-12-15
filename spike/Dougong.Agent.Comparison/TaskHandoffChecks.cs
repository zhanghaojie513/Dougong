using System.Diagnostics;
using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Agent.Comparison;

public static class TaskHandoffChecks
{
    public static async Task<int> RunAsync()
    {
        var failures = 0;
        foreach (var (name, check) in new (string, Func<Task>)[]
        {
            ("draft-requires-review-and-exact-revision", DraftAsync),
            ("session-builder-preserves-check-outcomes-and-sources", BuilderAsync),
            ("dirty-file-content-is-rechecked-even-with-same-git-status", DirtyAsync),
            ("branch-and-head-changes-are-visible", GitAsync),
            ("decision-revisions-are-rechecked", DecisionsAsync),
            ("journal-restart-and-exact-workspace-history", PersistenceAsync),
            ("handoff-collections-are-immutable", ImmutableAsync),
            ("fresh-agent-reads-files-without-original-conversation", FreshAgentAsync),
        })
        {
            try { await check(); Console.WriteLine("PASS " + name); }
            catch (Exception ex) { failures++; Console.WriteLine($"FAIL {name}: {ex}"); }
        }
        Console.WriteLine(failures == 0 ? "TASK-HANDOFF: ALL PASS" : $"TASK-HANDOFF: {failures} FAILURE(S)");
        return failures;
    }

    private static void Require(bool ok, string why) { if (!ok) throw new Exception(why); }
    private static TaskHandoffContent Content() => new("source-session", "Finish the parser", ["Build and tests pass"],
        "Parser implementation is ready", [new HandoffCheck("dotnet test", HandoffCheckStatus.NotRun)],
        ["Run the tests"], [], "Read src.txt, then run the pending test", [],
        [new DecisionMemorySource("session:source-session@1", "Implement the parser")], ["src.txt"]);
    private static async Task<TaskHandoffRevision> Commit(Env e, TaskHandoffContent? content = null)
    {
        var data = content ?? Content();
        var snap = await TaskHandoffWorkspace.CaptureAsync(e.Root, data.ReferencedFiles);
        var draft = await e.Store.SaveDraftAsync(e.Root, "handoff", 0, data, snap);
        return await e.Store.CommitAsync(e.Root, "handoff", draft.Revision, data, snap, "user");
    }
    private static async Task DraftAsync()
    {
        await using var e = await Env.CreateAsync();
        var content = Content() with { CompletionCriteria = [], NextStep = "" };
        var snap = await TaskHandoffWorkspace.CaptureAsync(e.Root);
        var draft = await e.Store.SaveDraftAsync(e.Root, "draft", 0, content, snap);
        try { await TaskHandoffContinuation.InspectAsync(draft); throw new Exception("草稿可接续"); }
        catch (InvalidOperationException) { }
        try { await e.Store.CommitAsync(e.Root, "draft", 1, content, snap, "user"); throw new Exception("不完整草稿可确认"); }
        catch (ArgumentException) { }
        await e.Store.CommitAsync(e.Root, "draft", 1, Content(), snap, "user");
        try { await e.Store.SaveDraftAsync(e.Root, "draft", 1, Content(), snap); throw new Exception("旧版本覆盖成功"); }
        catch (InvalidOperationException) { }
    }
    private static async Task BuilderAsync()
    {
        await using var e = await Env.CreateAsync();
        var path = Path.Combine(e.Root, "source.jsonl");
        await using (var log = await JsonlAgentStore.OpenAsync(path, "source-session"))
        {
            async Task Write(StoreRecordKind kind, object payload) => await log.CommitAsync(new StoreRecord(0, kind, JsonSerializer.SerializeToElement(payload)));
            await Write(StoreRecordKind.UserInput, "Implement the parser");
            await Write(StoreRecordKind.ToolCallStarted, new { id = "pass", tool = "shell", arguments = "{\"command\":\"dotnet build\"}" });
            await Write(StoreRecordKind.ToolCallCompleted, new { id = "pass", tool = "shell", outcome = "Succeeded", content = "{\"exitCode\":0}" });
            await Write(StoreRecordKind.ToolCallStarted, new { id = "fail", tool = "shell", arguments = "{\"command\":\"dotnet test\"}" });
            await Write(StoreRecordKind.ToolCallCompleted, new { id = "fail", tool = "shell", outcome = "Succeeded", content = "{\"exitCode\":1}" });
            await Write(StoreRecordKind.ToolCallStarted, new { id = "unknown", tool = "shell", arguments = "{\"command\":\"npm test\"}" });
            await Write(StoreRecordKind.ModelResponse, new { text = "Parser is ready; tests need attention", calls = Array.Empty<object>() });
        }
        var draft = await TaskHandoffDraftBuilder.FromSessionFileAsync("source-session", path);
        Require(draft.Checks.Select(c => c.Status).ToHashSet().SetEquals([HandoffCheckStatus.Passed, HandoffCheckStatus.Failed, HandoffCheckStatus.Unknown]), "检查状态被混淆");
        Require(draft.Checks.All(c => c.Evidence?.Reference.Contains("source-session@") == true), "检查无精确来源");
        Require(draft.CompletionCriteria.Count == 0 && draft.NextStep == "", "自动捏造了完成条件或下一步");
        Require(draft.Sources.Any(s => s.Reference.EndsWith("@1")), "目标来源丢失");
    }
    private static async Task DirtyAsync()
    {
        await using var e = await Env.CreateAsync();
        await File.AppendAllTextAsync(Path.Combine(e.Root, "src.txt"), "dirty");
        var saved = await Commit(e);
        var first = await TaskHandoffContinuation.InspectAsync(saved);
        var repeat = await TaskHandoffContinuation.InspectAsync(saved);
        Require(first.ReviewToken == repeat.ReviewToken, "稳定状态产生不同检查凭据");
        await File.AppendAllTextAsync(Path.Combine(e.Root, "src.txt"), "more");
        var next = await TaskHandoffContinuation.InspectAsync(saved);
        Require(saved.Snapshot.GitStatus == next.CurrentSnapshot.GitStatus, "测试没有保持同一 Git 状态");
        Require(next.Differences.Any(d => d.Contains("src.txt")) && first.ReviewToken != next.ReviewToken, "脏文件内容变化未被发现");
    }
    private static async Task GitAsync()
    {
        await using var e = await Env.CreateAsync();
        var saved = await Commit(e);
        await e.Git("checkout", "-b", "next");
        await File.WriteAllTextAsync(Path.Combine(e.Root, "src.txt"), "new version");
        await e.Git("add", "src.txt"); await e.Git("commit", "-m", "next");
        var report = await TaskHandoffContinuation.InspectAsync(saved);
        Require(report.Differences.Any(d => d.Contains("HEAD")) && report.Differences.Any(d => d.Contains("分支")), "Git 变化未显示");
    }
    private static async Task DecisionsAsync()
    {
        await using var e = await Env.CreateAsync();
        await using var decisions = await ProjectDecisionMemoryStore.OpenAsync(Path.Combine(e.Root, "decisions.jsonl"));
        var source = new DecisionMemorySource("session:s@1", "Choose stdio");
        await decisions.SaveAsync(e.Root, "transport", 0, "Transport", "stdio", "local", source, "user");
        var handoff = await Commit(e, Content() with { Decisions = [new HandoffDecisionReference("transport", 1)] });
        await decisions.SaveAsync(e.Root, "transport", 1, "Transport", "HTTP", "remote", source);
        var pending = await TaskHandoffContinuation.InspectAsync(handoff, decisions);
        Require(!pending.Differences.Any(d => d.Contains("决策")), "候选覆盖了生效决策");
        await decisions.SetStateAsync(e.Root, "transport", 2, MemoryArtifactState.Enabled, "user");
        var report = await TaskHandoffContinuation.InspectAsync(handoff, decisions);
        Require(report.Differences.Any(d => d.Contains("transport@1")), "关联决策更新未被发现");
    }
    private static async Task PersistenceAsync()
    {
        await using var e = await Env.CreateAsync();
        await Commit(e);
        await e.Store.DisposeAsync();
        await File.AppendAllTextAsync(e.Path, "{\"partial\":");
        await using var reopened = await TaskHandoffStore.OpenAsync(e.Path);
        Require((await reopened.ReadAsync(e.Root, "handoff", 2)) is { State: TaskHandoffState.Committed, IsIntact: true }, "确认状态未持久化");
        Require(await reopened.ReadAsync(e.Root + "-other", "handoff", 2) is null, "跨工作区读取交接");
        Require((await reopened.GetHistoryAsync(e.Root, "handoff")).Count == 2, "历史修订丢失");
    }
    private static async Task ImmutableAsync()
    {
        await using var e = await Env.CreateAsync();
        var criteria = new[] { "original" };
        var snapshot = await TaskHandoffWorkspace.CaptureAsync(e.Root);
        var content = Content() with { CompletionCriteria = criteria };
        var draft = await e.Store.SaveDraftAsync(e.Root, "immutable", 0, content, snapshot);
        criteria[0] = "mutated";
        ((IList<string>)draft.Content.CompletionCriteria)[0] = "mutated returned snapshot";
        var read = await e.Store.ReadAsync(e.Root, "immutable", 1);
        Require(read!.Content.CompletionCriteria[0] == "original" && read.IsIntact, "集合引用改变了持久化审批内容");
    }
    private static async Task FreshAgentAsync()
    {
        await using var e = await Env.CreateAsync();
        var saved = await Commit(e);
        var report = await TaskHandoffContinuation.InspectAsync(saved);
        using var client = new ScriptedChatClient(
            new ScriptedTurn(new ScriptedUpdate(FunctionCallId: "read-target", FunctionName: "read_file", ArgumentsJson: "{\"path\":\"src.txt\"}")),
            new ScriptedTurn(new ScriptedUpdate(Text: "Read src.txt; the dotnet test check is still pending.")));
        await using var store = new InMemoryAgentStore("fresh-session");
        var dispatcher = new ToolDispatcher(workspace: e.Root, pathGuard: new WorkspacePathGuard(e.Root));
        dispatcher.Register(new ReadFileTool(new LocalFileSystem(e.Root)));
        var runtime = new LoopAgentRuntime(client, dispatcher, new FixedStoreAccessor(store));
        var events = new List<AgentEvent>();
        await foreach (var item in runtime.RunAsync(new AgentRunRequest("fresh-session", "first-turn", [], report.ResumePrompt))) events.Add(item);
        var userMessages = client.ObservedHistory[0].Where(m => m.Role == Microsoft.Extensions.AI.ChatRole.User).ToArray();
        Require(userMessages.Length == 1 && userMessages[0].Text.Contains("src.txt") && userMessages[0].Text.Contains("dotnet test"), "新会话缺少文件或待执行检查");
        Require(events.OfType<AgentEvent.ToolCallCompleted>().Any(x => x.Result.Outcome == ToolCallOutcome.Succeeded
            && x.Result.Result!.Content.GetRawText().Contains("original")), "新会话没有通过真实文件工具读到目标文件：" + string.Join(" | ", events.Select(x => x.ToString())));
        Require(userMessages[0].Text.Contains("NotRun"), "待执行检查没有可读状态");
    }
    private sealed class Env(string root, TaskHandoffStore store) : IAsyncDisposable
    {
        public string Root => root;
        public string Path => System.IO.Path.Combine(root, "handoffs.jsonl");
        public TaskHandoffStore Store => store;
        public static async Task<Env> CreateAsync()
        {
            var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dg-handoff-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var e = new Env(root, await TaskHandoffStore.OpenAsync(System.IO.Path.Combine(root, "handoffs.jsonl")));
            await File.WriteAllTextAsync(System.IO.Path.Combine(root, "src.txt"), "original");
            await e.Git("init"); await e.Git("config", "user.name", "Test"); await e.Git("config", "user.email", "test@example.invalid");
            await e.Git("add", "src.txt"); await e.Git("commit", "-m", "initial");
            return e;
        }
        public async Task Git(params string[] args)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            await Task.WhenAll(process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync(), process.WaitForExitAsync());
            if (process.ExitCode != 0) throw new Exception("Git fixture failed: " + string.Join(' ', args));
        }
        public async ValueTask DisposeAsync()
        {
            await store.DisposeAsync();
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var file in Directory.EnumerateFiles(root, "*", options))
            {
                var attributes = File.GetAttributes(file);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
            }
            Directory.Delete(root, true);
        }
    }
}
