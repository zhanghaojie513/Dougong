using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dougong.Ai;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Experiment;

internal static class TransportChecks
{
    private const string Sse = """
        data: {"type":"message_start","message":{"usage":{"input_tokens":3,"output_tokens":0}}}

        data: {"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}

        data: {"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"do-not-persist-思考"}}

        data: {"type":"content_block_stop","index":0}

        data: {"type":"content_block_start","index":1,"content_block":{"type":"text","text":""}}

        data: {"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"茶☕"}}

        data: {"type":"content_block_stop","index":1}

        data: {"type":"content_block_start","index":2,"content_block":{"type":"tool_use","id":"call-1","name":"probe","input":{}}}

        data: {"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"{\"text\":\"一\"}"}}

        data: {"type":"content_block_stop","index":2}

        data: {"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":9}}

        data: {"type":"message_stop"}

        """;

    internal static async Task<Check[]> RunAsync(string root, CancellationToken ct)
    {
        var checks = new List<Check>();
        foreach (var name in new[] { "apply_edits", "submit_source", "read_file" })
        {
            var folder = MakeDirectory(root, "directed-" + name);
            var cap = name == "submit_source" ? 256 : 8192;
            JsonNode? wireRequest = null;
            using var client = new HttpClient(new TransportTraceHandler(folder, new CaptureHandler(async (request, token) =>
            {
                wireRequest = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token));
                return Response(Sse);
            }), "disabled", true, true));
            var payload = JsonSerializer.Serialize(new { tools = new[] { new { name } }, max_tokens = cap });
            using var body = new StringContent(payload, Encoding.UTF8, "application/json");
            var blocked = false;
            try { using var response = await client.PostAsync("https://example.invalid", body, ct); }
            catch (InvalidDataException) { blocked = true; }
            checks.Add(new("directed-tool-" + name, name == "read_file" ? blocked && wireRequest is null :
                !blocked && wireRequest?["tool_choice"]?["name"]?.GetValue<string>() == name &&
                wireRequest["tool_choice"]?["type"]?.GetValue<string>() == "tool" &&
                wireRequest["max_tokens"]?.GetValue<int>() == cap, "Only the selected edit or submit action can be sent with its unchanged output limit"));
        }
        foreach (var name in new[] { "read_file", "apply_edits", "submit_source" })
        {
            var folder = MakeDirectory(root, "read-first-" + name);
            var cap = name == "submit_source" ? 256 : 8192;
            JsonNode? wire = null;
            using var client = new HttpClient(new TransportTraceHandler(folder, new CaptureHandler(async (request, token) =>
            {
                wire = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token));
                return Response(Sse);
            }), "disabled", true, true, true));
            using var body = new StringContent(JsonSerializer.Serialize(new { tools = new[] { new { name } }, max_tokens = cap }));
            using var response = await client.PostAsync("https://example.invalid", body, ct);
            checks.Add(new("read-first-" + name, wire?["tool_choice"]?["name"]?.GetValue<string>() == name
                && wire["max_tokens"]?.GetValue<int>() == cap
                && (name == "submit_source" ? wire["stop_sequences"] is null :
                    wire["stop_sequences"]?.Deserialize<string[]>()?.SequenceEqual(new[]{"Let me ","```"}) == true),
                "Native action and unchanged cap, with prose stops only before handoff"));
        }
        var dir = MakeDirectory(root, "transport-fragments");
        using (var http = new HttpClient(new TransportTraceHandler(dir, new StubHandler(_ => Task.FromResult(Response(Sse, chunk: 1))))))
        using (var client = ChatClientFactory.Create(Config(), http))
        {
            var updates = new List<ChatResponseUpdate>();
            await foreach (var update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "test")], cancellationToken: ct)) updates.Add(update);
            var text = string.Concat(updates.SelectMany(u => u.Contents.OfType<TextContent>()).Select(c => c.Text));
            var tool = updates.SelectMany(u => u.Contents.OfType<FunctionCallContent>()).SingleOrDefault();
            checks.Add(new("trace-preserves-sdk-text-and-tool-args-under-byte-fragmentation", text == "茶☕" &&
                tool?.Arguments?["text"]?.ToString() == "一", "real Anthropic decoder receives unchanged UTF-8 bytes"));
            checks.Add(new("sdk-exposes-terminal-metadata-without-changing-text-or-tools", updates.Any(u => u.FinishReason == ChatFinishReason.ToolCalls
                && u.ModelId == "test" && u.AdditionalProperties?["dougong.stop-reason"]?.ToString() == "tool_use"), "standard consumers receive actual terminal facts"));
        }
        checks.Add(new("raw-usage-merges-start-input-and-delta-output", HistoricalExperiment.RawReportedTokens(dir) == 12,
            "Actual wire input=3 and final output=9 are merged within a single request; no cap inference"));
        using (var doc = Read(dir))
        {
            var r = doc.RootElement;
            checks.Add(new("trace-observes-thinking-ignored-by-sdk", !r.GetProperty("FirstThinkingMs").ValueKind.Equals(JsonValueKind.Null) &&
                r.GetProperty("EventCounts").GetProperty("content_block_delta:thinking_delta").GetInt32() == 1, "wire metadata independent of decoded content"));
            checks.Add(new("trace-recognizes-terminal-disposal", r.GetProperty("HasTerminalSignal").GetBoolean() &&
                r.GetProperty("StopReason").GetString() == "tool_use" && r.GetProperty("End").GetString() == "disposed-after-terminal",
                "SDK can stop consuming at message_delta before EOF"));
            checks.Add(new("trace-does-not-persist-payload-or-credentials", !doc.RootElement.GetRawText().Contains("do-not-persist", StringComparison.Ordinal) &&
                !doc.RootElement.GetRawText().Contains("x-api-key", StringComparison.OrdinalIgnoreCase), "only numeric usage and event metadata retained"));
        }

        dir = MakeDirectory(root, "transport-thinking-profile");
        JsonNode? sent = null;
        // Capture the final wire body, not the SDK options snapshot.
        using (var http = new HttpClient(new TransportTraceHandler(dir, new CaptureHandler(async (request, token) =>
        {
            sent = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token));
            return Response(Sse);
        }), "disabled")))
        using (var client = ChatClientFactory.Create(Config(), http))
            _ = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "profile test")], new ChatOptions { MaxOutputTokens = 77 }, ct);
        var expected = new AnthropicMessagesFormat().BuildBody("test", [new ChatMessage(ChatRole.User, "profile test")],
            new ChatOptions { MaxOutputTokens = 77 }, stream: true);
        expected["thinking"] = new JsonObject { ["type"] = "disabled" };
        checks.Add(new("trace-profile-only-adds-explicit-thinking-switch", JsonNode.DeepEquals(expected, sent), "model, messages, token budget and streaming remain identical"));
        using (var http = new HttpClient(new StubHandler(_ => Task.FromResult(Response(Sse.Replace("tool_use\"},\"usage", "max_tokens\"},\"usage", StringComparison.Ordinal))))))
        using (var client = ChatClientFactory.Create(Config(), http))
        {
            var result = await client.GetResponseAsync([new(ChatRole.User, "terminal metadata")], new ChatOptions { MaxOutputTokens = 8192 }, ct);
            checks.Add(new("sdk-nonstream-retains-real-length-model-and-requested-output", result.FinishReason == ChatFinishReason.Length && result.ModelId == "test"
                && result.AdditionalProperties?["dougong.maximum-output-tokens"] is int maximum && maximum == 8192, "aggregation preserves terminal metadata; no output quota reduction"));
            checks.Add(new("sdk-merges-partial-anthropic-usage-without-inventing-zero-input", result.Usage?.InputTokenCount == 3 && result.Usage.OutputTokenCount == 9,
                "message_delta output does not replace message_start input"));
        }
        using (var doc = Read(dir)) checks.Add(new("trace-records-effective-wire-thinking-setting",
            doc.RootElement.GetProperty("SentThinkingType").GetString() == "disabled" &&
            doc.RootElement.GetProperty("RequestedMaxTokens").GetInt32() == 77, "records sent request fields, not just an intent flag"));

        dir = MakeDirectory(root, "transport-read-cancel");
        var thinking = "data: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"thinking_delta\",\"thinking\":\"do-not-persist\"}}\n\n";
        using (var stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
        using (var http = new HttpClient(new TransportTraceHandler(dir, new StubHandler(_ => Task.FromResult(Response(thinking, stall: true))))))
        using (var client = ChatClientFactory.Create(Config(), http))
        {
            stop.CancelAfter(200);
            try { await foreach (var _ in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "test")], cancellationToken: stop.Token)) { } }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        using (var doc = Read(dir))
        {
            var r = doc.RootElement;
            checks.Add(new("trace-distinguishes-thinking-without-terminal-from-header-wait", r.GetProperty("End").GetString() == "read-cancelled" &&
                r.GetProperty("FirstThinkingMs").ValueKind == JsonValueKind.Number && r.GetProperty("FirstTextMs").ValueKind == JsonValueKind.Null &&
                !r.GetProperty("HasTerminalSignal").GetBoolean(), "body consumption was cancelled after a thinking frame"));
        }

        dir = MakeDirectory(root, "transport-output-limit");
        var rejected = false;
        using (var http = new HttpClient(new TransportTraceHandler(dir, new StubHandler(_ => Task.FromResult(Response(thinking +
            "data: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"max_tokens\"},\"usage\":{\"output_tokens\":8192}}\n\n"))))))
        using (var client = ChatClientFactory.Create(Config(), http))
        {
            try { await client.GetResponseAsync([new ChatMessage(ChatRole.User, "test")], cancellationToken: ct); }
            catch (InvalidWireResponseException) { rejected = true; }
        }
        using (var doc = Read(dir)) checks.Add(new("trace-keeps-output-limit-despite-sdk-no-content-error", rejected &&
            doc.RootElement.GetProperty("StopReason").GetString() == "max_tokens" &&
            doc.RootElement.GetProperty("HasTerminalSignal").GetBoolean() &&
            doc.RootElement.GetProperty("FirstTextMs").ValueKind == JsonValueKind.Null,
            "terminal output exhaustion is distinguishable from a stalled stream"));

        dir = MakeDirectory(root, "transport-header-cancel");
        using (var stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
        using (var http = new HttpClient(new TransportTraceHandler(dir, new StubHandler(async token =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return Response("");
        }))))
        using (var client = ChatClientFactory.Create(Config(), http))
        {
            stop.CancelAfter(100);
            try { await foreach (var _ in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "test")], cancellationToken: stop.Token)) { } }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        using (var doc = Read(dir)) checks.Add(new("trace-records-cancellation-before-headers",
            doc.RootElement.GetProperty("End").GetString() == "headers-cancelled" &&
            doc.RootElement.GetProperty("FirstByteMs").ValueKind == JsonValueKind.Null, "no response was received"));

        dir = MakeDirectory(root, "transport-http-error");
        using (var http = new HttpClient(new TransportTraceHandler(dir, new StubHandler(_ =>
            Task.FromResult(Response("{\"error\":\"do-not-persist\"}", status: HttpStatusCode.TooManyRequests))))))
        using (var client = ChatClientFactory.Create(Config(), http))
        {
            try { await client.GetResponseAsync([new ChatMessage(ChatRole.User, "test")], cancellationToken: ct); }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests) { }
        }
        using (var doc = Read(dir)) checks.Add(new("trace-keeps-http-error-status-without-error-body",
            doc.RootElement.GetProperty("HttpStatus").GetInt32() == 429 && !doc.RootElement.GetRawText().Contains("do-not-persist", StringComparison.Ordinal),
            "HTTP status is distinct from model stream timeout"));

        dir = MakeDirectory(root, "transport-oversized");
        var trace = new WireTrace(Path.Combine(dir, "transport-01.json"));
        trace.Headers(200, "text/event-stream");
        trace.Accept(Encoding.UTF8.GetBytes("data: " + new string('x', 70000) + "\n\ndata: {\"type\":\"message_stop\"}\n\n"));
        trace.End("disposed");
        using (var doc = Read(dir)) checks.Add(new("trace-bounds-lines-and-recovers-after-oversized-frame",
            doc.RootElement.GetProperty("OversizedLines").GetInt32() == 1 && doc.RootElement.GetProperty("HasTerminalSignal").GetBoolean(),
            "bounded metadata parser resumes after newline"));
        foreach (var streaming in new[] { false, true })
        {
            var boundedDir = MakeDirectory(root, "recording-output-bound-" + streaming);
            JsonNode? boundedWire = null;
            using var boundedHttp = new HttpClient(new TransportTraceHandler(boundedDir, new CaptureHandler(async (request, token) =>
            {
                boundedWire = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token));
                return Response(Sse);
            }), "disabled"));
            using var bounded = new RecordingClient(ChatClientFactory.Create(Config(), boundedHttp), boundedDir, maximumOutputTokens: 8192);
            var options = new ChatOptions { MaxOutputTokens = 2048 };
            if (streaming) { await foreach (var _ in bounded.GetStreamingResponseAsync([new(ChatRole.User, "bounded")], options, ct)) { } }
            else await bounded.GetResponseAsync([new(ChatRole.User, "bounded")], options, ct);
            checks.Add(new("recording-honors-smaller-output-bound-" + streaming,
                boundedWire?["max_tokens"]?.GetValue<int>() == 2048 && options.MaxOutputTokens == 2048,
                "Actual wire retains pinned bound and caller options are not mutated"));
        }
        return checks.ToArray();
    }

    private static ChatProviderConfig Config() => new()
    {
        Name = "test", BaseUrl = "https://example.invalid", Model = "test", Protocol = ChatProtocol.AnthropicMessages,
    };
    private static string MakeDirectory(string root, string name)
    {
        var dir = Path.Combine(root, name); Directory.CreateDirectory(dir); return dir;
    }
    private static JsonDocument Read(string dir) => JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "transport-01.json")));
    private static HttpResponseMessage Response(string body, int chunk = 1024, bool stall = false, HttpStatusCode status = HttpStatusCode.OK)
    {
        var content = new StreamContent(new FragmentStream(Encoding.UTF8.GetBytes(body), chunk, stall));
        content.Headers.ContentType = new MediaTypeHeaderValue(status == HttpStatusCode.OK ? "text/event-stream" : "application/json");
        return new(status) { Content = content };
    }

    private sealed class StubHandler(Func<CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(cancellationToken);
    }

    private sealed class CaptureHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    private sealed class FragmentStream(byte[] bytes, int chunk, bool stall) : Stream
    {
        private int _position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position == bytes.Length && stall) await Task.Delay(Timeout.Infinite, cancellationToken);
            var count = Math.Min(Math.Min(chunk, buffer.Length), bytes.Length - _position);
            bytes.AsMemory(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }
    }
}
