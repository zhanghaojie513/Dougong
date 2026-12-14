using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Agent.Comparison;

public static class ProjectMemoryChecks
{
    public static async Task<int> RunAsync()
    {
        var failed = 0;
        foreach (var (name, check) in new (string, Func<Task> )[]
        {
            ("candidates-do-not-replace-active-decisions", CandidatesAsync),
            ("approval-replaces-and-history-preserves-source", RevisionsAsync),
            ("stale-and-concurrent-writes-are-rejected", ConcurrencyAsync),
            ("workspace-isolation-includes-history-and-mutations", IsolationAsync),
            ("revoke-and-restart-preserve-state", RestartAsync),
            ("recall-has-chinese-search-and-total-budget", RecallAsync),
            ("incomplete-tail-recovered-and-corruption-rejected", RecoveryAsync),
            ("tools-preserve-candidate-state-and-exact-citations", ToolsAsync),
            ("writer-lease-and-cancellation-preserve-history", LeaseAsync),
        })
        {
            try { await check(); Console.WriteLine("PASS " + name); }
            catch (Exception ex) { failed++; Console.WriteLine($"FAIL {name}: {ex.Message}"); }
        }
        Console.WriteLine(failed == 0 ? "PROJECT-MEMORY: ALL PASS" : $"PROJECT-MEMORY: {failed} FAILURE(S)");
        return failed;
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private static readonly DecisionMemorySource Source = new("session:test@42", "用户确认采用 stdio 通信。");

    private static Task<ProjectDecisionMemory> Save(ProjectDecisionMemoryStore s, string ws, int revision = 0,
        string text = "桌面端采用 stdio 通信", string? actor = "user", string id = "transport") =>
        s.SaveAsync(ws, id, revision, "桌面端通信", text, "复用进程边界", Source, actor);

    private static async Task CandidatesAsync()
    {
        await using var env = await Env.CreateAsync();
        await Save(env.Store, env.Workspace, actor: null);
        Require((await env.Store.SearchAsync(env.Workspace, "通信")).Items.Count == 0, "候选被召回");
        await env.Store.SetStateAsync(env.Workspace, "transport", 1, MemoryArtifactState.Enabled, "reviewer");
        await Save(env.Store, env.Workspace, 2, "候选改为 HTTP", actor: null);
        var recalled = (await env.Store.SearchAsync(env.Workspace, "通信")).Items.Single();
        Require(recalled.Revision == 2 && recalled.Text.Contains("stdio"), "候选覆盖了旧的有效决策");
    }

    private static async Task RevisionsAsync()
    {
        await using var env = await Env.CreateAsync();
        var first = await Save(env.Store, env.Workspace);
        var nextSource = new DecisionMemorySource("document:design.md:23", "新部署方案采用 HTTP", DateTimeOffset.UtcNow);
        await env.Store.SaveAsync(env.Workspace, "transport", 1, "通信方式", "改用 HTTP", "远程部署", nextSource);
        await env.Store.SetStateAsync(env.Workspace, "transport", 2, MemoryArtifactState.Enabled, "reviewer");
        var hit = (await env.Store.SearchAsync(env.Workspace, "HTTP")).Items.Single();
        var history = await env.Store.GetHistoryAsync(env.Workspace, "transport");
        Require(hit.Revision == 3 && hit.SourceReference == nextSource.Reference, "未召回新版本");
        Require(history.Count == 3 && history.Last().Source == first.Source && history.All(m => m.IsIntact), "原始来源或历史丢失");
        Require(!(first with { Source = nextSource }).IsIntact, "摘要未绑定来源");
    }

    private static async Task ConcurrencyAsync()
    {
        await using var env = await Env.CreateAsync();
        await Save(env.Store, env.Workspace);
        async Task<bool> TrySave(string text)
        {
            try { await Save(env.Store, env.Workspace, 1, text); return true; }
            catch (InvalidOperationException) { return false; }
        }
        var results = await Task.WhenAll(TrySave("方案一"), TrySave("方案二"));
        Require(results.Count(x => x) == 1, "并发写未执行版本检查");
        try
        {
            await env.Store.SetStateAsync(env.Workspace, "transport", 1, MemoryArtifactState.Revoked, "user");
            throw new Exception("旧版本撤销竟成功");
        }
        catch (InvalidOperationException) { }
    }

    private static async Task IsolationAsync()
    {
        await using var env = await Env.CreateAsync();
        await Save(env.Store, env.Workspace);
        var other = env.Workspace + "-other";
        Require((await env.Store.SearchAsync(other, "")).Items.Count == 0, "跨工作区召回");
        Require((await env.Store.GetHistoryAsync(other, "transport")).Count == 0, "跨工作区读取来源");
        try { await Save(env.Store, other, 1); throw new Exception("跨工作区覆盖"); }
        catch (InvalidOperationException) { }
    }

    private static async Task RestartAsync()
    {
        await using var env = await Env.CreateAsync();
        await Save(env.Store, env.Workspace);
        await Save(env.Store, env.Workspace, 1, "尚待批准", actor: null);
        await env.Store.SetStateAsync(env.Workspace, "transport", 2, MemoryArtifactState.Revoked, "user");
        await env.Store.DisposeAsync();
        await using var reopened = await ProjectDecisionMemoryStore.OpenAsync(env.Path);
        Require((await reopened.SearchAsync(env.Workspace, "")).Items.Count == 0, "重启后复活已撤销的记忆");
        Require((await reopened.GetHistoryAsync(env.Workspace, "transport")).Count == 3, "重启后历史丢失");
    }

    private static async Task RecallAsync()
    {
        await using var env = await Env.CreateAsync();
        await Save(env.Store, env.Workspace, text: "部署采用 stdio。" + new string('界', 1800));
        var recall = await env.Store.SearchAsync(env.Workspace, "部署方式", maxChars: 256);
        Require(recall.Items.Count == 1 && recall.Truncated, "中文查询或截断失效");
        var hit = recall.Items.Single();
        Require(hit.Text.Length + hit.Title.Length + hit.DecisionId.Length + hit.SourceReference.Length <= 256,
            "输出超预算");
        Require((await env.Store.SearchAsync(env.Workspace, "zzzznotfound")).Items.Count == 0, "空查询结果被替换成库存");
        await Save(env.Store, env.Workspace, text: "équipe déploiement", id: "unicode");
        Require((await env.Store.SearchAsync(env.Workspace, "déploiement")).Items.Any(m => m.DecisionId == "unicode"),
            "带重音符的词语无法召回");
    }

    private static async Task RecoveryAsync()
    {
        await using var env = await Env.CreateAsync();
        await Save(env.Store, env.Workspace);
        await env.Store.DisposeAsync();
        await File.AppendAllTextAsync(env.Path, "{\"DecisionId\":\"partial");
        await using (var recovered = await ProjectDecisionMemoryStore.OpenAsync(env.Path))
        {
            await Save(recovered, env.Workspace, 1, "修订后仍可读取");
        }
        var data = await File.ReadAllTextAsync(env.Path);
        await File.WriteAllTextAsync(env.Path, data.Replace("stdio", "altered", StringComparison.Ordinal));
        try { await using var bad = await ProjectDecisionMemoryStore.OpenAsync(env.Path); throw new Exception("损坏记录未被拒绝"); }
        catch (InvalidDataException) { }
    }

    private static async Task ToolsAsync()
    {
        await using var env = await Env.CreateAsync();
        var dispatcher = new ToolDispatcher(approver: new Allow(), workspace: env.Workspace);
        dispatcher.Register(new ProjectDecisionMemoryTool(env.Store, env.Workspace, "search"));
        dispatcher.Register(new ProjectDecisionMemoryTool(env.Store, env.Workspace, "read"));
        dispatcher.Register(new ProjectDecisionMemoryTool(env.Store, env.Workspace, "propose"));
        await Save(env.Store, env.Workspace);
        var found = await dispatcher.DispatchAsync(new ToolInvocation("search", "project_memory_search",
            JsonSerializer.SerializeToElement(new { query = "通信" })));
        Require(found.Outcome == ToolCallOutcome.Succeeded && found.Result!.Content.GetProperty("Items").GetArrayLength() == 1,
            "dispatcher 检索未接通");
        var exact = await dispatcher.DispatchAsync(new ToolInvocation("read", "project_memory_read",
            JsonSerializer.SerializeToElement(new { decision_id = "transport", revision = 1 })));
        Require(exact.Result!.Content.GetProperty("memory").GetProperty("Source").GetProperty("Reference").GetString() == Source.Reference,
            "精确来源不可读");
        var proposed = await dispatcher.DispatchAsync(new ToolInvocation("propose", "project_memory_propose",
            JsonSerializer.SerializeToElement(new
            {
                decision_id = "model-proposal", title = "模型提议", decision = "使用候选方案",
                rationale = "尚待用户审核", source_reference = "session:test@43", source_excerpt = "提议原文",
            })));
        Require(proposed.Outcome == ToolCallOutcome.Succeeded &&
            !(await env.Store.SearchAsync(env.Workspace, "候选方案")).Items.Any(), "模型提议直接生效");
    }

    private static async Task LeaseAsync()
    {
        await using var env = await Env.CreateAsync();
        await Save(env.Store, env.Workspace);
        try { await using var second = await ProjectDecisionMemoryStore.OpenAsync(env.Path); throw new Exception("允许第二个写者"); }
        catch (IOException) { }
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try
        {
            await env.Store.SaveAsync(env.Workspace, "cancelled", 0, "取消", "不应提交", "已取消操作", Source,
                cancellationToken: cancel.Token);
            throw new Exception("被取消的写入成功");
        }
        catch (OperationCanceledException) { }
        Require((await env.Store.ListAsync(env.Workspace)).Count == 1, "取消操作改变了历史");
    }

    private sealed class Allow : IToolApprover
    {
        public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(ToolApprovalDecision.Allow());
    }

    private sealed class Env(string root, ProjectDecisionMemoryStore store) : IAsyncDisposable
    {
        public string Workspace => System.IO.Path.Combine(root, "workspace");
        public string Path => System.IO.Path.Combine(root, "decisions.jsonl");
        public ProjectDecisionMemoryStore Store => store;
        public static async Task<Env> CreateAsync()
        {
            var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dg-decision-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            return new Env(root, await ProjectDecisionMemoryStore.OpenAsync(System.IO.Path.Combine(root, "decisions.jsonl")));
        }
        public async ValueTask DisposeAsync()
        {
            await store.DisposeAsync();
            Directory.Delete(root, recursive: true);
        }
    }
}
