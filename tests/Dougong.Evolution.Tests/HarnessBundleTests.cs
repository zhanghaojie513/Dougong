using System.Runtime.CompilerServices;
using System.Text.Json;
using Dougong.Agent;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Tests;

public sealed class HarnessBundleTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "harness-bundles-" + Guid.NewGuid().ToString("N"));
    internal static HarnessBundle Bundle(string prompt, string[]? checks = null, string[]? tools = null) => new("application", [
        new(HarnessAssetKind.SystemPrompt, "main", prompt),
        new(HarnessAssetKind.ContextPolicy, "context", JsonSerializer.Serialize(new HarnessContextPolicy(32000, 512))),
        new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy(tools ?? []))),
        new(HarnessAssetKind.CompletionCheck, "completion", JsonSerializer.Serialize(new HarnessCompletionPolicy(checks ?? ["task"]))),
    ]);
    [Fact]
    public async Task Whole_bundle_activation_and_rollback_keep_existing_sessions_pinned()
    {
        var store = new HarnessBundleStore(_root);
        var a = await store.ImportAsync(Bundle("original")); var b = await store.ImportAsync(Bundle("candidate", ["task", "checked"]));
        Assert.Null(await store.GetActiveAsync("application"));
        await store.ActivateAsync(a, 0, "initial");
        var old = await store.BindSessionAsync("old", "application");
        await store.ActivateAsync(b, 1, "reviewed");
        var next = await store.BindSessionAsync("new", "application");
        Assert.Equal("original", old.Bundle.Assets.Single(x => x.Kind == HarnessAssetKind.SystemPrompt).Content);
        Assert.Equal(new[] { "task", "checked" }, next.Completion.RequiredChecks);
        Assert.Equal(old.Binding, (await new HarnessBundleStore(_root).BindSessionAsync("old", "application")).Binding);
        await store.RollbackAsync("application", 2, "rollback");
        Assert.Equal(a, (await store.GetActiveAsync("application"))!.Version);
        Assert.Equal(b, (await store.BindSessionAsync("new", "application")).Binding.Version);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ActivateAsync(b, 1, "stale ABA"));
    }
    [Fact]
    public async Task Concurrent_writers_cannot_activate_the_same_revision()
    {
        var store = new HarnessBundleStore(_root);
        var a = await store.ImportAsync(Bundle("a")); var b = await store.ImportAsync(Bundle("b"));
        async Task<bool> Activate(HarnessBundleVersion version)
        { try { await new HarnessBundleStore(_root).ActivateAsync(version, 0, "race"); return true; } catch (InvalidOperationException) { return false; } }
        Assert.Single(await Task.WhenAll(Activate(a), Activate(b)), x => x);
    }
    [Fact]
    public async Task Snapshot_hashes_fail_closed_but_live_sessions_keep_verified_memory()
    {
        var store = new HarnessBundleStore(_root); var a = await store.ImportAsync(Bundle("a")); await store.ActivateAsync(a, 0, "a");
        var pinned = await store.BindSessionAsync("live", "application");
        await File.WriteAllTextAsync(Path.Combine(_root, "versions/application", a.ContentHash, "bundle.json"), "{}");
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadAsync(a));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.BindSessionAsync("live", "application"));
        Assert.Equal("a", pinned.Bundle.Assets.Single(x => x.Kind == HarnessAssetKind.SystemPrompt).Content);
    }
    [Fact]
    public async Task Policies_are_applied_to_real_runtime_not_just_stored_as_text()
    {
        var store = new HarnessBundleStore(_root); var version = await store.ImportAsync(Bundle("candidate prompt", tools: ["allowed"]));
        await store.ActivateAsync(version, 0, "fixture"); var pinned = await store.BindSessionAsync("session", "application");
        using var client = new CaptureClient();
        var runtime = pinned.CreateRuntime(client, [new Tool("allowed"), new Tool("denied")], new Approver());
        AgentRunOutcome? native = null;
        await foreach (var e in runtime.RunAsync(new("session", "turn", [], "task", 2))) if (e is AgentEvent.RunFinished f) native = f.Outcome;
        Assert.Equal(AgentRunOutcome.Completed, native);
        Assert.Contains("candidate prompt", client.Prompt);
        Assert.Equal(512, client.MaxOutput);
        Assert.Equal(new[] { "allowed" }, client.ToolNames);
        Assert.False(pinned.AcceptCompletion(native!.Value, []));
        Assert.False(pinned.AcceptCompletion(native.Value, [new("task", true, "")]));
        Assert.True(pinned.AcceptCompletion(native.Value, [new("task", true, "host-check.json")]));
        Assert.False(pinned.AcceptCompletion(native.Value, [new("task", true, "proof"), new("extra", false, "failure")]));
        Assert.False(pinned.AcceptCompletion(AgentRunOutcome.Failed, [new("task", true, "proof")]));
    }
    [Fact]
    public async Task Compiler_replaces_the_named_asset_and_validates_the_resulting_bundle()
    {
        var original = Bundle("old");
        var candidate = HarnessBundleCompiler.Apply(original, new("fix", [2], [new(HarnessAssetKind.SystemPrompt, "main", "new")]));
        Assert.Equal("old", original.Assets[0].Content);
        Assert.Equal("new", candidate.Assets.Single(a => a.Kind == HarnessAssetKind.SystemPrompt).Content);
        var store = new HarnessBundleStore(_root);
        Assert.Equal(await store.ImportAsync(original), await store.ImportAsync(original with { Assets = original.Assets.Reverse().ToArray() }));
        Assert.Throws<InvalidDataException>(() => HarnessBundleCompiler.Apply(original, new("bad", [2], [new(HarnessAssetKind.SdkPatch, "repo", "patch")])));
    }
    [Fact]
    public async Task Incomplete_and_duplicate_policies_never_publish_a_bundle()
    {
        var store = new HarnessBundleStore(_root); var b = Bundle("old");
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ImportAsync(b with { Assets = b.Assets.Where(a => a.Kind != HarnessAssetKind.ToolPolicy).ToArray() }));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ImportAsync(b with { Assets = b.Assets.Concat([b.Assets[1]]).ToArray() }));
        await Assert.ThrowsAsync<ArgumentException>(() => store.ImportAsync(b with { Name = "../escape" }));
    }
    private sealed class CaptureClient : IChatClient
    {
        internal string Prompt = ""; internal int? MaxOutput; internal string[] ToolNames = [];
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Prompt = string.Join("\n", messages.Select(m => m.Text)); MaxOutput = options!.MaxOutputTokens;
            ToolNames = options.ReadToolDeclarations().Select(t => t.Id).ToArray(); await Task.CompletedTask;
            yield return new(ChatRole.Assistant, "complete");
        }
        public object? GetService(Type type, object? key = null) => null;
        public void Dispose() { }
    }
    private sealed class Tool(string name) : IAgentTool
    {
        public ToolDescriptor Descriptor { get; } = new(name, name, "1", "fixture", JsonSerializer.SerializeToElement(new { type = "object", properties = new { } }));
        public ToolPermission DescribePermission(JsonElement args) => new(ToolAccess.None, true, [], [], []);
        public ToolExecutionPlan DescribeExecution(JsonElement args) => ToolExecutionPlan.Serial;
        public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation i, CancellationToken ct) => ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new { ok = true })));
    }
    private sealed class Approver : IToolApprover
    {
        public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest r, CancellationToken ct = default) => ValueTask.FromResult(ToolApprovalDecision.Allow("fixture"));
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
