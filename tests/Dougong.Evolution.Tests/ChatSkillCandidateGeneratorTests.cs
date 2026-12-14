using System.Text.Json;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Tests;

public sealed class ChatSkillCandidateGeneratorTests
{
    private static SkillCandidateRequest Request => new("Skill text", ["protected"], [new("dev-1", "Prompt", "Failure", "evidence-1")]);
    [Fact]
    public async Task Uses_only_development_contract_and_bounded_tool_free_request()
    {
        using var client = new Client((messages, options) =>
        {
            var input = messages.ToArray();
            Assert.Equal(2, input.Length);
            Assert.Equal(ChatRole.System, input[0].Role);
            Assert.Contains("dev-1", input[1].Text);
            Assert.DoesNotContain("ValidationTasks", input[1].Text);
            Assert.Null(options!.Tools);
            Assert.Equal(2048, options.MaxOutputTokens);
            return new(new ChatMessage(ChatRole.Assistant, """{"markdown":"new skill","hypothesis":"Observed failure","failureTaskIds":["dev-1"]}"""));
        });
        var proposal = await new ChatSkillCandidateGenerator(client, 2048).ProposeAsync(Request, default);
        Assert.Equal("new skill", proposal.Markdown);
        Assert.Equal("dev-1", Assert.Single(proposal.FailureTaskIds));
    }
    [Theory]
    [InlineData("not JSON")]
    [InlineData("null")]
    public async Task Malformed_outputs_cannot_become_candidates(string text)
    {
        using var client = new Client((_, _) => new(new ChatMessage(ChatRole.Assistant, text)));
        await Assert.ThrowsAsync<InvalidDataException>(() => new ChatSkillCandidateGenerator(client).ProposeAsync(Request, default));
    }
    [Fact]
    public async Task Tool_requests_are_rejected()
    {
        using var client = new Client((_, _) => new(new ChatMessage(ChatRole.Assistant,
            [new FunctionCallContent("call", "activate", new Dictionary<string, object?>())])));
        await Assert.ThrowsAsync<InvalidDataException>(() => new ChatSkillCandidateGenerator(client).ProposeAsync(Request, default));
    }
    private sealed class Client(Func<IEnumerable<ChatMessage>, ChatOptions?, ChatResponse> respond) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => Task.FromResult(respond(messages, options));
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type type, object? key = null) => null;
        public void Dispose() { }
    }
}
