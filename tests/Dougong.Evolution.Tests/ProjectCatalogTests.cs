using System.Runtime.CompilerServices;
using System.Text.Json;
using Dougong.Agent;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Tests;

public sealed class ProjectCatalogTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
    private static HarnessBehavior Probe(string module, int x, int y) =>
        new(module, JsonSerializer.SerializeToElement(x), JsonSerializer.SerializeToElement(y));
    private static HarnessProject Case() => new("double-value", "twice doubles; next adds one after doubling",
        new() { ["twice.js"] = "function twice(x){return x}", ["next.js"] = "function next(x){return x}" },
        [Probe("next.js", 1, 3)], [Probe("twice.js", 123456, 246912), Probe("next.js", -4, -7)]);

    [Fact]
    public void HostChainsTheDeclaredModulesAndChecksEachStage()
    {
        var p = Case() with
        {
            Examples = [Probe("next.js", 3, 7) with { Via = ["twice.js"] }],
            Tests = [Probe("twice.js", 2, 4), Probe("next.js", 5, 6), Probe("next.js", 5, 11) with { Via = ["twice.js"] }]
        };
        var catalog = new HarnessProjectCatalog([p]);
        Dictionary<string, string> code = new() { ["twice.js"] = "function twice(x){return x+x}", ["next.js"] = "function next(x){return x+1}" };
        Assert.Equal(4, catalog.CountPassed(p.Id, code));
        Assert.Throws<InvalidDataException>(() => new HarnessProjectCatalog([p with { Examples = [Probe("next.js", 3, 7) with { Via = ["missing.js"] }] }]));
        Assert.Throws<InvalidDataException>(() => new HarnessProjectCatalog([p with { Examples = [Probe("next.js", 3, 7) with { Via = ["next.js"] }] }]));
    }

    [Fact]
    public void RejectsOverlapsPathsAndMissingTests()
    {
        var p = Case();
        Assert.Throws<InvalidDataException>(() => new HarnessProjectCatalog([p, p with { Id = "other", Requirement = "another" }]));
        Assert.Throws<InvalidDataException>(() => new HarnessProjectCatalog([p with { Tests = p.Examples }]));
        Assert.Throws<InvalidDataException>(() => new HarnessProjectCatalog([p with { Tests = [p.Tests[0]] }]));
        p.Files["../bad.js"] = "function bad(){}";
        Assert.Throws<InvalidDataException>(() => new HarnessProjectCatalog([p]));
    }

    [Fact]
    public void OfflineReviewIncludesPublicAndPrivateTests()
    {
        var catalog = new HarnessProjectCatalog([Case()]);
        Dictionary<string, string> modules = new() { ["twice.js"] = "function twice(x){return 2*x}" };
        Assert.Throws<InvalidDataException>(() => catalog.CountPassed("double-value", modules));
        modules.Add("next.js", "function next(x){return twice(x)+1}");
        Assert.Equal(3, catalog.CountPassed("double-value", modules));
        modules["next.js"] = "function next(x){return 3}";
        Assert.Equal(2, catalog.CountPassed("double-value", modules));
        Assert.Throws<OperationCanceledException>(() => catalog.CountPassed("double-value", modules, new CancellationToken(true)));
    }

    [Fact]
    public async Task TransferRejectsInsufficientDomainsBeforeAnyTrial()
    {
        var catalog = new HarnessProjectCatalog([Case()]);
        using var model = new Client("x+x");
        var service = await catalog.OpenAsync(root, "config", model, u => new(u.TotalTokenCount, null, "PLAN"));
        await Assert.ThrowsAsync<ArgumentException>(() => service.EvaluateProjectTransferAsync("not-a-run",
            new Dictionary<string, string> { ["first"] = "finance", ["second"] = "finance" }));
        Assert.Equal(0, model.Step);
        Assert.False(Directory.Exists(Path.Combine(root, "examples")));
    }

    [Fact]
    public void PrivateUnicodeProbesRejectCodeUnitIterationDespiteAsciiSuccess()
    {
        static HarnessBehavior Test(string module, string input, string output) =>
            new(module, JsonSerializer.Deserialize<JsonElement>(input), JsonSerializer.Deserialize<JsonElement>(output));
        var project = new HarnessProject("symbols","Split and join Unicode code points.",
            new() { ["split.js"]="function split(s){return null}", ["join.js"]="function join(xs){return null}" },
            [Test("split.js","\"ab\"","[\"a\",\"b\"]"), Test("join.js","[\"a\",\"b\"]","\"ab\"")],
            [Test("split.js","\"😀Ω\"","[\"😀\",\"Ω\"]"), Test("join.js","[\"😀\"]","\"😀\"")]);
        var catalog = new HarnessProjectCatalog([project]);
        Dictionary<string,string> code = new()
        {
            ["split.js"]="function split(s){return s.split('')}",
            ["join.js"]="function join(xs){return xs.every(x=>x.length===1)?xs.join(''):null}"
        };
        Assert.Equal(2,catalog.CountPassed(project.Id,code));
        code["split.js"]="function split(s){return Array.from(s)}";
        code["join.js"]="function join(xs){return xs.every(x=>Array.from(x).length===1)?xs.join(''):null}";
        Assert.Equal(4,catalog.CountPassed(project.Id,code));
    }

    [Theory]
    [InlineData("x+x", true)]
    [InlineData("2*x", true)]
    [InlineData("2", false)]
    [InlineData("(()=>{while(true){x++}})()", false)]
    [InlineData("require('fs')", false)]
    public async Task IndependentBehaviorChecksAndAtomicRetry(string expression, bool pass)
    {
        var p = Case();
        var catalog = new HarnessProjectCatalog([p]);
        p.Files.Clear();
        using var model = new Client(expression);
        var service = await catalog.OpenAsync(root, "test", model, u => new(u.TotalTokenCount, null, "PLAN"));
        var store = new HarnessBundleStore(Path.Combine(root, "store"));
        var bundle = await store.ReadAsync((await service.ActiveAsync())!.Version);
        var flow = new HarnessWorkflowPolicy("inspect_project", "submit_project") { EditSequence = true };
        var revised = await store.ImportAsync(bundle with
        {
            Assets = [..bundle.Assets,
            new(HarnessAssetKind.Workflow,"flow",JsonSerializer.Serialize(flow))]
        });
        await store.ActivateAsync(revised, 1, "test");
        var task = catalog.Example(p.Id);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.ServeAsync("bad", task with { Prompt = "other" }));
        var reply = await service.ServeAsync("test", task);
        Assert.Equal(pass, reply.Evaluation.Passed);
        Assert.Equal(pass, reply.Evaluation.Checks.Single(c => c.Name == "behavior").Passed);
        Assert.Equal(4, model.Step);
        Assert.Equal(40, reply.Evaluation.Metrics!.Usage.Tokens);
        Assert.Equal(pass || expression == "2", File.Exists(Path.Combine(root, "projects", reply.Evaluation.EvidenceId + ".json")));
        if (pass)
        {
            var changes = JsonSerializer.Deserialize<JsonElement>(reply.Output).GetProperty("changes");
            Assert.Equal(2, changes.GetArrayLength());
        }
    }

    [Fact]
    public async Task ValidatedPairCanTransferOnceWithoutTrainingOrReactivation()
    {
        var tasks = Enumerable.Range(0, 14).Select(i =>
        {
            var p = Case();
            return p with
            {
                Id = "task-" + i,
                Requirement = p.Requirement + " variant " + i,
                Files = p.Files.ToDictionary(x => x.Key, x => x.Value + " // " + i)
            };
        }).ToArray();
        var catalog = new HarnessProjectCatalog(tasks);
        using var model = new Client("x+x", campaign: true);
        var service = await catalog.OpenAsync(root, "test", model, u => new(u.TotalTokenCount, null, "PLAN"));
        foreach (var p in tasks.Take(2)) await service.ReserveAsync(catalog.Example(p.Id));
        foreach (var p in tasks.Skip(2).Take(10))
            Assert.True((await service.ServeAsync(p.Id, catalog.Example(p.Id))).Recorded);
        var cycle = await service.AdvanceAsync();
        Assert.Equal("Promoted", cycle.Stage);
        var active = await service.ActiveAsync();
        var plan = new Dictionary<string, string> { ["task-12"] = "domain-a", ["task-13"] = "domain-b" };
        var transfer = await service.EvaluateProjectTransferAsync(cycle.RunId!, plan);
        Assert.Equal(HarnessEvolutionOutcome.ValidatedCandidate, transfer.Outcome);
        Assert.Equal(4, transfer.TaskExecutions);
        Assert.Equal(0, transfer.Rounds);
        Assert.Equal(active, await service.ActiveAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EvaluateProjectTransferAsync(cycle.RunId!, plan));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ServeAsync("replay", catalog.Example("task-12")));
        Assert.Empty(Directory.GetFiles(Path.Combine(root, "reserved")));
    }

    private sealed class Client(string expression, bool campaign = false) : IChatClient
    {
        internal int Step;
        public void Dispose() { }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var output = """{"comparison":"exact","requireJson":true,"requiredFields":[]}""";
            Assert.False(messages.Last().Text.StartsWith('{'), "A proven receipt mismatch must not call the planner model.");
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, output))
            { Usage = new() { TotalTokenCount = 20 } });
        }
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            var n = Step++ % 4;
            var tools = options.ReadToolDeclarations().Select(t => t.Id).ToArray();
            if (campaign && tools.Length == 2) await Task.Delay(15, cancellationToken);
            else Assert.Equal(n == 0 ? ["inspect_project"] : n < 3 ? ["submit_project"] : Array.Empty<string>(), tools);
            var text = string.Join("\n", messages.Select(m => m.Text));
            Assert.DoesNotContain("246912", text);
            if (!campaign && n == 2) Assert.Contains("No changes", text);
            if (n == 3) yield return new(ChatRole.Assistant, "ack");
            else
            {
                var args = new Dictionary<string, object?>();
                if (n > 0)
                {
                    args["twice"] = "function twice(x){return " + expression + "}";
                    args["next"] = n == 1 ? "function next(x){return 0}" : "function next(x){return twice(x)+1}";
                }
                yield return new(ChatRole.Assistant, [new FunctionCallContent("call-" + n, n == 0 ? "inspect_project" : "submit_project", args)]);
            }
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(new() { TotalTokenCount = 10 })])
            { FinishReason = n == 3 ? ChatFinishReason.Stop : ChatFinishReason.ToolCalls };
        }
    }
}
