using Dougong.Agent;
using Microsoft.Extensions.AI;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Dougong.Evolution.Tests;

public sealed class HarnessServiceTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    [Fact]
    public void Rubric_distinguishes_bytes_values_and_fields()
    {
        var json = new HarnessRubric("json", true, ["x"]);
        const string a = """{"x":1}""", b = """{ "x":1 }""";
        json.Calibrate(new(a, [b], ["{}", "invalid", """{"x":2,"x":1}"""]));
        Assert.Throws<InvalidDataException>(() => json.Calibrate(new(a, [], [b])));
        Assert.Throws<InvalidDataException>(() => json.Grade("{}", "{}", "sample"));
        Assert.False((json with { Comparison = "exact" }).Grade(a, b, "sample").Last().Passed);
        Assert.Throws<InvalidDataException>(() => (json with { Comparison = "always" }).Grade(a, a, "sample"));
        var terms = new HarnessRubric("terms", false, []);
        terms.Calibrate(new("Paris\nFrance", ["Paris, France"], ["Paris", "France"]));
    }

    [Fact]
    public void Projection_preserves_order_and_rejects_collisions()
    {
        var grouping = new HarnessGrouping(3, new Dictionary<string, string> { { "ship", "Released" }, { "review", "Pending" } }, "Other");
        Assert.Equal("""{"Released":["c10","c11"],"Pending":[],"Other":["a22"]}""",
            grouping.Project("header\nc10a\tship(core): now\na22b\thold\nc11b\tship: next"));
        Assert.Null(grouping.Project("header\nc10a\tship\nc10b\treview"));
        Assert.Null(grouping.Project("header\nmissing-key"));
        Assert.Throws<InvalidDataException>(() => (grouping with { KeyLength = 0 }).Project("header"));
    }

    [Fact]
    public async Task A_grouping_workflow_cannot_run_with_tools()
    {
        var bundle = HarnessBundleTests.Bundle("baseline", tools: ["read"]);
        var workflow = new HarnessWorkflowPolicy { Grouping = new(3, new Dictionary<string, string> { { "ship", "Released" } }, "Other") };
        var store = new HarnessBundleStore(root);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ImportAsync(bundle with
        { Assets = [.. bundle.Assets, new(HarnessAssetKind.Workflow, "flow", JsonSerializer.Serialize(workflow))] }));
    }

    [Fact]
    public async Task Rejects_modified_held_input_before_replay()
    {
        using var model = new Model();
        var service = await Open(model);
        await service.ReserveAsync(TaskFor(11));
        var file = Directory.GetFiles(Path.Combine(root, "examples")).Single();
        await File.WriteAllTextAsync(file, File.ReadAllText(file).Replace("text-11", "changed"));
        await service.ReserveAsync(TaskFor(12));
        for (int i = 0; i < 10; i++) await service.ServeAsync(i.ToString(), TaskFor(i));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.AdvanceAsync());
        Assert.Equal(1, model.Generations);
    }

    private sealed class Approver : IToolApprover
    {
        public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest request, CancellationToken ct = default)
            => throw new InvalidOperationException();
    }

    private sealed class Model : IChatClient
    {
        public int Generations;
        public bool Fault, Truncate, Unmetered;
        public string? Override;
        public void Dispose() { }
        public object? GetService(Type type, object? key = null) => null;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Generations++;
            var data = messages.Last().Text;
            Assert.DoesNotContain("reserved", data);
            Assert.DoesNotContain("calibration-only", data);
            string output = """{"comparison":"exact","requireJson":false,"requiredFields":[]}""";
            if (data.StartsWith('{'))
            {
                using var doc = JsonDocument.Parse(data);
                var evidence = doc.RootElement.GetProperty("request").GetProperty("observations")[0].GetProperty("evidenceId").GetString();
                output = JsonSerializer.Serialize(new { diagnosis = "missing", hypothesis = "echo", evidenceIds = new[] { evidence }, systemInstruction = "echo-input" });
            }
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, Override ?? output))
            { Usage = new UsageDetails { TotalTokenCount = 25 } });
        }
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var list = messages.ToArray();
            var candidate = list.Any(m => m.Text.Contains("echo-input"));
            await Task.Delay(candidate ? 3 : 15, cancellationToken);
            yield return new(ChatRole.Assistant, candidate && !Fault ? list.Last().Text : "wrong");
            yield return new ChatResponseUpdate(ChatRole.Assistant, Unmetered ? [] : [new UsageContent(new UsageDetails { TotalTokenCount = 40 })])
            { FinishReason = Truncate ? ChatFinishReason.Length : ChatFinishReason.Stop };
        }
    }

    private Task<HarnessService> Open(Model model, string config = "test") => HarnessService.OpenAsync(
        new(root, config, "repeat the input", HarnessBundleTests.Bundle("baseline", ["reference"]),
            new("calibration-only", [], ["incorrect"])), model, u => new(u.TotalTokenCount, null, "PLAN"), _ => [], new Approver());

    private static HarnessExample TaskFor(int n) => new("task-" + n, "text-" + n, "text-" + n);

    [Fact]
    public async Task Calibrated_service_promotes_once_then_rolls_back_after_restart()
    {
        using var model = new Model();
        var service = await Open(model);
        await service.ReserveAsync(new("v1", "reserved one", "reserved one"));
        await service.ReserveAsync(new("v2", "reserved two", "reserved two"));
        for (int i = 0; i < 10; i++) Assert.True((await service.ServeAsync(i.ToString(), TaskFor(i))).Recorded);
        Assert.False((await service.ServeAsync("duplicate", TaskFor(0))).Recorded);
        var result = await service.AdvanceAsync();
        Assert.Equal("Promoted", result.Stage);
        Assert.Single(Directory.GetFiles(root, "harness.zip", SearchOption.AllDirectories));
        Assert.Equal(2, model.Generations);
        service = await Open(model);
        Assert.Equal(2, model.Generations);
        Assert.False((await service.ServeAsync("0", TaskFor(0))).Recorded);
        for (int i = 10; i < 20; i++)
        {
            model.Fault = i >= 17;
            var reply = await service.ServeAsync(i.ToString(), TaskFor(i));
            Assert.Equal(!model.Fault, reply.Evaluation.Passed);
        }
        Assert.Equal("RolledBack", (await service.AdvanceAsync()).Stage);
        Assert.Equal(3, (await service.ActiveAsync())!.Revision);
        Assert.Equal("Monitoring", (await (await Open(model)).AdvanceAsync()).Stage);
    }

    [Fact]
    public async Task Rejects_configuration_drift_and_holdout_reuse()
    {
        using var model = new Model();
        var service = await Open(model);
        await Assert.ThrowsAsync<InvalidDataException>(() => Open(model, "other-model"));
        await service.ReserveAsync(TaskFor(1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ServeAsync("s", TaskFor(1)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReserveAsync(TaskFor(1) with { Key = "copy" }));
        await File.WriteAllTextAsync(Path.Combine(root, "contract.json"), File.ReadAllText(Path.Combine(root, "contract.json")).Replace("exact", "terms"));
        await Assert.ThrowsAsync<InvalidDataException>(() => Open(model));
        Assert.Equal(1, model.Generations);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unusable_measurement_or_truncation_never_reaches_planning(bool truncate)
    {
        using var model = new Model { Truncate = truncate, Unmetered = !truncate };
        var service = await Open(model);
        await service.ReserveAsync(TaskFor(11)); await service.ReserveAsync(TaskFor(12));
        for (int i = 0; i < 10; i++) Assert.False((await service.ServeAsync(i.ToString(), TaskFor(i))).Evaluation.Completed);
        Assert.Equal("AwaitingEvidence", (await service.AdvanceAsync()).Stage);
        Assert.Equal(1, model.Generations);
    }

    [Fact]
    public async Task Business_comparison_is_selected_calibrated_and_pinned()
    {
        using var model = new Model { Override = """{"comparison":"casefold-v1","requireJson":false,"requiredFields":[]}""" };
        var options = new HarnessServiceOptions(root, "business", "ignore letter case", HarnessBundleTests.Bundle("test", ["reference"]),
            new("WRONG", ["wrong"], ["bad"]))
        { Comparisons = [new("casefold-v1", "Ordinal case-insensitive comparison", StringComparer.OrdinalIgnoreCase.Equals)] };
        Task<HarnessService> Start(HarnessServiceOptions o) => HarnessService.OpenAsync(o, model, u => new(u.TotalTokenCount, null, "PLAN"), _ => [], new Approver());
        await Start(options);
        var service = await Start(options);
        Assert.True((await service.ServeAsync("a", new("key", "prompt", "Wrong"))).Evaluation.Passed);
        await Assert.ThrowsAsync<InvalidDataException>(() => Start(options with { Comparisons = [] }));
        Assert.Equal(1, model.Generations);
    }

    [Fact]
    public async Task Generated_policy_cannot_supply_its_own_grade()
    {
        using var model = new Model { Override = """{"comparison":"exact","requireJson":false,"requiredFields":[],"passed":true}""" };
        await Assert.ThrowsAsync<JsonException>(() => Open(model));
        Assert.False(File.Exists(Path.Combine(root, "contract.json")));
    }
}
