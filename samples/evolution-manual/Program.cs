using System.Runtime.CompilerServices;
using System.Text;
using Dougong.Agent;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

internal static class Program
{
    private static string Markdown(string body) => "---\nname: greeting\ndescription: Team greeting instructions.\n---\n" + body + "\n";

    private static async Task<int> Main(string[] args)
    {
        // A deterministic worker for the cross-process CAS acceptance test; no model or network.
        if (args.Length == 4 && args[0] == "--try-activate")
        {
            var store = new SkillVersionStore(args[1]);
            var version = await store.ImportFileAsync(args[2]);
            try
            {
                var active = await store.ActivateAsync(version, long.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture), "Explicit worker activation");
                Console.WriteLine("activated revision " + active.Revision);
                return 0;
            }
            catch (InvalidOperationException) { Console.WriteLine("revision conflict"); return 3; }
        }
        if (args.Length != 0) { Console.Error.WriteLine("Usage: dotnet run --project samples/evolution-manual"); return 2; }

        var root = Path.Combine(Path.GetTempPath(), "dougong-evolution-sample-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SkillVersionStore(root);
            var original = await store.ImportAsync(Markdown("Use the original greeting."));
            var reviewed = await store.ImportAsync(Markdown("Use the reviewed greeting."));
            if (await store.GetActiveAsync("greeting") is not null) throw new InvalidOperationException("Import must not activate.");

            var first = await store.ActivateAsync(original, 0, "Host explicitly approves original");
            var oldSession = await store.BindSessionAsync("session-original", "greeting");
            var second = await store.ActivateAsync(reviewed, first.Revision, "Host explicitly approves reviewed version");
            var newSession = await store.BindSessionAsync("session-reviewed", "greeting");
            await AssertAgentLoadsAsync(oldSession, "Use the original greeting.", root);
            await AssertAgentLoadsAsync(newSession, "Use the reviewed greeting.", root);

            var rollback = await store.RollbackAsync("greeting", second.Revision, "Host explicitly rolls back");
            var afterRollback = await store.BindSessionAsync("session-after-rollback", "greeting");
            await AssertAgentLoadsAsync(afterRollback, "Use the original greeting.", root);
            // Reopen the store and the existing session: durable binding still selects reviewed.
            var reopened = await new SkillVersionStore(root).BindSessionAsync("session-reviewed", "greeting");
            await AssertAgentLoadsAsync(reopened, "Use the reviewed greeting.", root);
            if (rollback.Revision != 3 || rollback.Version != original) throw new InvalidOperationException("Rollback failed.");
            Console.WriteLine("PASS: import, explicit activation, Agent loading, durable session pinning and rollback (no API key).");
            return 0;
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    private static async Task AssertAgentLoadsAsync(PinnedSkillSession session, string expected, string workspace)
    {
        var dispatcher = new ToolDispatcher(new SampleApprover(), workspace: workspace, sessionId: session.Binding.SessionId);
        dispatcher.Register(session.CreateTool());
        using var client = new ScriptedClient();
        var runtime = new LoopAgentRuntime(client, dispatcher)
        {
            SystemPrompt = "Load the greeting skill before answering.\n" + session.CatalogText,
        };
        var answer = new StringBuilder();
        AgentRunOutcome? outcome = null;
        await foreach (var evt in runtime.RunAsync(new(session.Binding.SessionId, "turn-1", [], "Load greeting", 3)))
        {
            if (evt is AgentEvent.TextDelta text) answer.Append(text.Text);
            if (evt is AgentEvent.RunFinished finished) outcome = finished.Outcome;
        }
        if (outcome != AgentRunOutcome.Completed || !answer.ToString().Contains(expected, StringComparison.Ordinal)
            || !dispatcher.DispatchedInvocations.Contains("load-greeting"))
            throw new InvalidOperationException("Pinned Skill did not pass through the real Agent/dispatcher loop.");
        Console.WriteLine("Loaded pinned version for " + session.Binding.SessionId + ": " + session.Binding.Version.ContentHash[..12]);
    }

    private sealed class SampleApprover : IToolApprover
    {
        public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest request, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(ToolApprovalDecision.Allow("Sample approves only the registered in-memory Skill loader"));
    }
    private sealed class ScriptedClient : IChatClient
    {
        private int _turn;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException("Sample uses streaming.");
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            if (++_turn == 1)
                yield return new(ChatRole.Assistant, [new FunctionCallContent("load-greeting", "skill", new Dictionary<string, object?> { ["name"] = "greeting" })]);
            else
                yield return new(ChatRole.Assistant, messages.Where(m => m.Role == ChatRole.Tool).SelectMany(m => m.Contents.OfType<FunctionResultContent>()).Last().Result?.ToString() ?? "missing");
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
