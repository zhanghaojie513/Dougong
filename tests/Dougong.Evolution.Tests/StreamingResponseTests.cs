using Dougong.Agent;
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
        Assert.Equal(terminal, error.Data["dougong.sse.terminal"]);
        Assert.Equal(terminal ? "output_limit" : "missing_terminal", error.Data["dougong.sse.reason"]);
        Assert.Equal(1, error.Data["dougong.sse.thinking"]);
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

    [Fact]
    public async Task RequiredToolRejectsTruncatedArgumentsAndAcceptsLongCompleteStream()
    {
        var options = new ChatOptions { ToolMode = ChatToolMode.RequireSpecific("submit_fix"), AllowMultipleToolCalls = false }
            .Attach([new ToolDescriptor("submit_fix","submit_fix","1","test",
                System.Text.Json.JsonSerializer.SerializeToElement(new { type="object" }))]);
        var format = new AnthropicMessagesFormat();
        var messages = new[] { new ChatMessage(ChatRole.User, "test") };
        var choice = format.BuildBody("model", messages, options, true)["tool_choice"]!;
        Assert.Equal("submit_fix", choice["name"]!.GetValue<string>());
        Assert.True(choice["disable_parallel_tool_use"]!.GetValue<bool>());
        const string start = """data: {"type":"content_block_start","index":0,"content_block":{"type":"tool_use","name":"submit_fix","id":"t"}}""";
        const string part = """data: {"type":"content_block_delta","index":0,"delta":{"type":"input_json_delta","partial_json":"{}"}}""";
        const string stop = """data: {"type":"message_delta","delta":{"stop_reason":"tool_use"}}""";
        var body = start+"\n\n"+part+"\n\n";
        using var broken = new HttpClient(new StreamHandler(body));
        using var first = new HttpClientChatClient("https://example.invalid","key","model",format,broken);
        var error = await Assert.ThrowsAsync<InvalidWireResponseException>(() => first.GetResponseAsync(messages,options));
        Assert.Equal("missing_terminal",error.Data["dougong.sse.reason"]);
        using var complete = new HttpClient(new StreamHandler(string.Concat(Enumerable.Repeat("data: {\"type\":\"ping\"}\n\n",8200))+body+stop+"\n\n"));
        using var second = new HttpClientChatClient("https://example.invalid","key","model",format,complete);
        var response = await second.GetResponseAsync(messages,options);
        Assert.Equal("submit_fix",Assert.Single(response.Messages.SelectMany(m=>m.Contents).OfType<FunctionCallContent>()).Name);
    }

    [Fact]
    public async Task MeteredLimitRecordsUsageWithoutInventingASubmission()
    {
        const string body = """
            data: {"type":"message_start","message":{"usage":{"input_tokens":31}}}

            data: {"type":"message_delta","delta":{"stop_reason":"max_tokens"},"usage":{"output_tokens":8192}}

            """;
        using var http = new HttpClient(new StreamHandler(body));
        using var client = new HttpClientChatClient("https://example.invalid","key","model",new AnthropicMessagesFormat(),http);
        var response = await client.GetResponseAsync([new ChatMessage(ChatRole.User,"test")],
            new ChatOptions { ToolMode=ChatToolMode.RequireSpecific("submit_fix") });
        Assert.Equal(ChatFinishReason.Length,response.FinishReason);
        Assert.Equal(8223L,response.Usage?.TotalTokenCount);
        Assert.Empty(response.Messages.SelectMany(m=>m.Contents));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreservesOpeningArgumentsButRejectsConflictingDeltas(bool conflict)
    {
        const string start = """data: {"type":"content_block_start","index":0,"content_block":{"type":"tool_use","name":"submit_fix","id":"t","input":{"edits":[]}}}""";
        const string part = """data: {"type":"content_block_delta","index":0,"delta":{"type":"input_json_delta","partial_json":"{}"}}""";
        const string stop = """data: {"type":"message_delta","delta":{"stop_reason":"tool_use"}}""";
        using var http=new HttpClient(new StreamHandler(start+"\n\n"+(conflict?part+"\n\n":"")+stop+"\n\n"));
        using var client=new HttpClientChatClient("https://example.invalid","key","model",new AnthropicMessagesFormat(),http);
        var response=await client.GetResponseAsync([new ChatMessage(ChatRole.User,"test")]);
        var call=Assert.Single(response.Messages.SelectMany(m=>m.Contents).OfType<FunctionCallContent>());
        if(conflict)
        {
            Assert.NotNull(call.Exception);
            Assert.Null(call.Arguments);
        }
        else Assert.True(call.Arguments!.ContainsKey("edits"));
    }
}
