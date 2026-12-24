using Dougong.Ai;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Tests;

public sealed class StreamingResponseTests
{
    private sealed class StreamHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(new HttpResponseMessage { Content = new StringContent(body, System.Text.Encoding.UTF8, "text/event-stream") });
    }

    [Theory]
    [InlineData(true, "已达到输出上限")]
    [InlineData(false, "未收到终止信号")]
    public async Task EmptyThinkingStreamReportsTerminationWithoutLeakingContent(bool terminal, string expected)
    {
        const string thinking = """data: {"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"private-data"}}""";
        const string stop = """data: {"type":"message_delta","delta":{"stop_reason":"max_tokens"}}""";
        using var http = new HttpClient(new StreamHandler(thinking + "\n\n" + (terminal ? stop : "")));
        using var client = new HttpClientChatClient("https://example.invalid", "key", "model", new AnthropicMessagesFormat(), http);
        var error = await Assert.ThrowsAsync<InvalidWireResponseException>(async () =>
        {
            await foreach (var update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "test")]))
                Assert.Empty(update.Text);
        });
        Assert.Contains(expected, error.Message);
        Assert.Contains("1 条 thinking_delta", error.Message);
        Assert.DoesNotContain("private-data", error.Message);
    }

    private sealed class Response(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage { Content = new StringContent(body) });
    }

    private static async Task<string> Read(string body)
    {
        using var http = new HttpClient(new Response(body));
        using var client = new HttpClientChatClient("https://example.invalid", "unused", "test",
            new AnthropicMessagesFormat(), http);
        var response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "test")]);
        return response.Text;
    }

    [Theory]
    [InlineData("data:", "\ndata:")]
    [InlineData("data: ", "")]
    [InlineData("data:", "")]
    public async Task ReadsOptionalSpaceAndSplitEvents(string prefix, string separator)
    {
        var frame = prefix + "{\"type\":\"content_block_delta\",\"index\":0," + separator +
            "\"delta\":{\"type\":\"text_delta\",\"text\":\"ok\"}}";
        Assert.Equal("ok", await Read(": ping\n" + frame + "\n\ndata:[DONE]\n\n"));
    }

    [Theory]
    [InlineData("<html>gateway</html>", 0)]
    [InlineData("data:{\"type\":\"ping\"}\n\n", 1)]
    public async Task ReportsPayloadCountWithoutPersistingBody(string body, int count)
    {
        var ex = await Assert.ThrowsAsync<InvalidWireResponseException>(() => Read(body));
        Assert.Equal(count, ex.Data["dougong.sse.payloadCount"]);
        Assert.DoesNotContain(body, ex.Message);
    }
}
