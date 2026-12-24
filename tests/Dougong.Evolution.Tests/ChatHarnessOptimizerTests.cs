using System.Text.Json;
using Dougong.Agent;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Tests;
public sealed class ChatHarnessOptimizerTests
{
    private sealed class Client(Func<ChatMessage[], ChatOptions?, ChatResponse> f) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => Task.FromResult(f(messages.ToArray(), options));
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type type, object? key = null) => null;
        public void Dispose() { }
    }
    [Fact]
    public async Task Bundle_optimizer_sees_only_development_and_uses_host_pricing_not_model_cost_claims()
    {
        var request = new HarnessOptimizationRequest(HarnessBundleTests.Bundle("old"),
            [new("d1", "Development", "Actual failure", [new("task", false, "proof")], "proof", false, new(0, 1, new(100, 0.01m, "USD")))]);
        using var client = new Client((messages, options) =>
        {
            Assert.Equal(2, messages.Length); Assert.Null(options!.Tools); Assert.Equal(4096, options.MaxOutputTokens);
            Assert.DoesNotContain("ValidationTasks", messages[1].Text); Assert.Contains("d1", messages[1].Text);
            return new(new ChatMessage(ChatRole.Assistant, JsonSerializer.Serialize(new
            { bundle = HarnessBundleTests.Bundle("new"), hypothesis = "Fix observed failure", sourceTaskIds = new[] { "d1" }, cost = 0 })))
            { Usage = new UsageDetails { InputTokenCount = 50, OutputTokenCount = 10 } };
        });
        var result = await new ChatHarnessBundleOptimizer(client, _ => 0.006m, maximumOutputTokens: 4096).ProposeAsync(request, default);
        Assert.Equal(60, result.Usage.Tokens); Assert.Equal(0.006m, result.Usage.Cost);
        Assert.Equal("new", result.Bundle.Assets.Single(a => a.Kind == HarnessAssetKind.SystemPrompt).Content);
    }
    [Fact]
    public async Task Missing_provider_usage_stays_unknown_instead_of_becoming_zero()
    {
        using var client = new Client((_, _) => new(new ChatMessage(ChatRole.Assistant, JsonSerializer.Serialize(new
        { bundle = HarnessBundleTests.Bundle("new"), hypothesis = "Fix", sourceTaskIds = new[] { "d1" } }))));
        var result = await new ChatHarnessBundleOptimizer(client, _ => 0).ProposeAsync(new(HarnessBundleTests.Bundle("old"), []), default);
        Assert.Null(result.Usage.Tokens); Assert.Null(result.Usage.Cost);
    }
    [Fact]
    public async Task Single_json_fence_is_normalized_without_rewriting_bundle_or_evidence()
    {
        var bundle = HarnessBundleTests.Bundle("new");
        var json = JsonSerializer.Serialize(new { bundle, hypothesis = "Fix", sourceTaskIds = new[] { "d1" } });
        using var client = new Client((_, _) => new(new ChatMessage(ChatRole.Assistant, "```json\n" + json + "\n```"))
        { Usage = new UsageDetails { InputTokenCount = 50, OutputTokenCount = 10 } });
        var result = await new ChatHarnessBundleOptimizer(client, _ => 0).ProposeAsync(new(HarnessBundleTests.Bundle("old"), []), default);
        Assert.Null(result.RejectionRule); Assert.Equal("new", result.Bundle.Assets.Single(a => a.Kind == HarnessAssetKind.SystemPrompt).Content);
        Assert.Equal(new[] { "d1" }, result.SourceTaskIds); Assert.Equal(60, result.Usage.Tokens);
    }
    [Theory]
    [InlineData("not JSON")]
    [InlineData("explanation\n```json\n{}\n```")]
    [InlineData("{\"bundle\":null,\"hypothesis\":\"bad\",\"sourceTaskIds\":[\"d1\"]}")]
    public async Task Invalid_default_optimizer_response_returns_charged_rejection_without_activation(string text)
    {
        using var client = new Client((_, _) => new(new ChatMessage(ChatRole.Assistant, text))
        { Usage = new UsageDetails { InputTokenCount = 50, OutputTokenCount = 10 } });
        var original = HarnessBundleTests.Bundle("old");
        var result = await new ChatHarnessBundleOptimizer(client, _ => 0.006m).ProposeAsync(new(original, []), default);
        Assert.Equal("bundle-response-schema", result.RejectionRule); Assert.Same(original, result.Bundle);
        Assert.Empty(result.SourceTaskIds); Assert.Equal(60, result.Usage.Tokens); Assert.Equal(0.006m, result.Usage.Cost);
    }
    private static HarnessEvidence Evidence => new("session", new(2, FeedbackRating.Negative, "Fixture", FeedbackCategory.TaskResult, "v1", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch),
        [new(1, StoreRecordKind.UserInput, JsonSerializer.SerializeToElement("Task")), new(2, StoreRecordKind.ModelResponse, JsonSerializer.SerializeToElement(new { text = "failed" }))], true, false, []);
    [Fact]
    public async Task Sdk_patch_generation_is_tool_free_bounded_and_cites_committed_evidence()
    {
        using var client = new Client((messages, options) =>
        {
            Assert.Null(options!.Tools); Assert.Equal(8192, options.MaxOutputTokens);
            Assert.Contains("Value.cs", messages[1].Text); Assert.Contains(new string('a', 40), messages[1].Text);
            return new(new ChatMessage(ChatRole.Assistant, JsonSerializer.Serialize(new { hypothesis = "Fix", evidenceSequences = new[] { 2 }, patch = SdkPatchValidatorTests.Patch })));
        });
        var planner = new ChatSdkPatchPlanner(client, new(new string('a', 40), new Dictionary<string, string> { ["Value.cs"] = "old" }));
        var result = await planner.ProposeAsync(Evidence, new(HarnessRoute.Sdk, "Host diagnosis", [2]), default);
        Assert.Equal(HarnessAssetKind.SdkPatch, Assert.Single(result.Changes).Kind);
        Assert.Equal(SdkPatchValidatorTests.Patch, result.Changes[0].Content);
        await Assert.ThrowsAsync<InvalidDataException>(() => planner.ProposeAsync(Evidence, new(HarnessRoute.Application, "wrong lane", [2]), default));
    }
    [Fact]
    public async Task Sdk_patch_generation_redacts_secrets_before_the_model_sees_evidence()
    {
        var evidence = Evidence with
        {
            Feedback = Evidence.Feedback with { Note = "contact ops@example.com" },
            Records = [Evidence.Records[0], new(2, StoreRecordKind.ModelResponse, JsonSerializer.SerializeToElement(new { text = "token sk-secretvalue99" }))],
        };
        using var client = new Client((messages, _) =>
        {
            Assert.DoesNotContain("ops@example.com", messages[1].Text);
            Assert.DoesNotContain("sk-secretvalue99", messages[1].Text);
            Assert.Contains("[redacted]", messages[1].Text);
            Assert.Contains("Value.cs", messages[1].Text);
            return new(new ChatMessage(ChatRole.Assistant, JsonSerializer.Serialize(new { hypothesis = "Fix", evidenceSequences = new[] { 2 }, patch = SdkPatchValidatorTests.Patch })));
        });
        var planner = new ChatSdkPatchPlanner(client, new(new string('a', 40), new Dictionary<string, string> { ["Value.cs"] = "old" }));
        var result = await planner.ProposeAsync(evidence, new(HarnessRoute.Sdk, "Host diagnosis for ops@example.com", [2]), default);
        Assert.Equal(HarnessAssetKind.SdkPatch, Assert.Single(result.Changes).Kind);
        Assert.Contains("sk-secretvalue99", evidence.Records[1].Payload.GetRawText());
    }
    [Fact]
    public async Task Bundle_optimizer_redacts_secrets_in_development_observations()
    {
        var request = new HarnessOptimizationRequest(HarnessBundleTests.Bundle("old"),
            [new("d1", "mail a@example.com", "password=hunter2", [new("task", false, "proof")], "proof", false, null)]);
        using var client = new Client((messages, _) =>
        {
            Assert.DoesNotContain("a@example.com", messages[1].Text);
            Assert.DoesNotContain("hunter2", messages[1].Text);
            Assert.Contains("[redacted]", messages[1].Text);
            Assert.Contains("d1", messages[1].Text);
            return new(new ChatMessage(ChatRole.Assistant, JsonSerializer.Serialize(new
            { bundle = HarnessBundleTests.Bundle("new"), hypothesis = "Fix", sourceTaskIds = new[] { "d1" } })));
        });
        var result = await new ChatHarnessBundleOptimizer(client, _ => 0).ProposeAsync(request, default);
        Assert.Equal("new", result.Bundle.Assets.Single(a => a.Kind == HarnessAssetKind.SystemPrompt).Content);
    }
    [Fact]
    public async Task Generated_sdk_proposals_cannot_cite_unrelated_log_records()
    {
        using var client = new Client((_, _) => new(new ChatMessage(ChatRole.Assistant, "{\"hypothesis\":\"Fix\",\"evidenceSequences\":[999],\"patch\":\"diff\"}")));
        var planner = new ChatSdkPatchPlanner(client, new(new string('a', 40), new Dictionary<string, string> { ["Value.cs"] = "old" }));
        await Assert.ThrowsAsync<InvalidDataException>(() => planner.ProposeAsync(Evidence, new(HarnessRoute.Sdk, "fixture", [2]), default));
    }
    [Fact]
    public async Task Application_proposal_bridge_rejects_incomplete_source_evidence()
    {
        await Task.CompletedTask;
        var proposal = new HarnessChangeProposal("Fix", [2], [new(HarnessAssetKind.SystemPrompt, "main", "new")]);
        Assert.Throws<InvalidDataException>(() => new ApplicationProposalOptimizer(Evidence with { Complete = false }, proposal));
        var optimizer = new ApplicationProposalOptimizer(Evidence, proposal, "EUR");
        var result = await optimizer.ProposeAsync(new(HarnessBundleTests.Bundle("old"), [new("d1", "task", "failure", [], "proof", false, null)]), default);
        Assert.Equal("EUR", result.Usage.Currency);
    }
}
