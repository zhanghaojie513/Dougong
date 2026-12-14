using System.Text.Json;
using Dougong.Agent;
using Dougong.Ai;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Experiment;

internal static class ArgumentDecodeChecks
{
    internal static async Task<Check[]> RunAsync(string root, CancellationToken ct)
    {
        var checks = new List<Check>();
        foreach (var format in new IChatWireFormat[] { new AnthropicMessagesFormat(), new OpenAiChatCompletionsFormat(), new OpenAiResponsesFormat() })
        {
            var valid = Decode(format, """{"source_hash":"v1","edits":[{"start_line":1,"new_text":"茶"}]}""");
            checks.Add(new("wire-valid-arguments-" + format.Protocol, valid.Exception is null && valid.Arguments?.ContainsKey("edits") == true, "nested valid arguments survive decoding"));
            var invalid = new[]
            {
                """{"source_hash":"first","source_hash":"second"}""",
                """{"source_hash":"same","source_hash":"same"}""",
                """{"source_hash":"first","source_\u0068ash":"second"}""",
                """{"edits":[{"start_line":1,"start_line":2}]}""",
                """{"opts":{"path":"one","path":"two"}}""",
                """[1,2]""", """{"unfinished": """,
            };
            var safelyRejected = true;
            foreach (var json in invalid)
            {
                try
                {
                    var call = Decode(format, json);
                    safelyRejected &= call.Exception is JsonException && call.Arguments is null;
                }
                catch (Exception) { safelyRejected = false; }
            }
            checks.Add(new("wire-rejects-ambiguous-arguments-" + format.Protocol, safelyRejected, "duplicates (including nested/escaped names), malformed and non-object arguments are marked, not thrown or partially accepted"));
            var caseDistinct = Decode(format, """{"path":"one","Path":"two"}""");
            var empty = Decode(format, "{}");
            checks.Add(new("wire-valid-empty-and-distinct-keys-" + format.Protocol, caseDistinct.Exception is null && caseDistinct.Arguments?.Count == 2 && empty.Exception is null, "ordinal property identity and valid empty object preserved"));
        }
        var path = Path.Combine(root, "argument-runtime.jsonl");
        var session = Guid.NewGuid().ToString("N");
        await using var store = await JsonlAgentStore.OpenAsync(path, session, ct);
        var dispatcher = new ToolDispatcher(new ExperimentApprover(), sessionId: session, turnId: "probe", workspace: root, store: store);
        var tool = new CountTool();
        dispatcher.Register(tool);
        using var client = new MarkedCallClient();
        var runtime = new LoopAgentRuntime(client, dispatcher, new FixedStoreAccessor(store));
        var events = new List<AgentEvent>();
        await foreach (var e in runtime.RunAsync(new AgentRunRequest(session, "probe", [], "test invalid call", 2), ct)) events.Add(e);
        checks.Add(new("wire-mapping-error-never-executes-tool", tool.Executions == 0 && events.OfType<AgentEvent.RunFinished>().Last().Outcome == AgentRunOutcome.InvalidModelResponse,
            "a mapping error cannot turn into an empty no-argument call"));
        return checks.ToArray();
    }

    private static FunctionCallContent Decode(IChatWireFormat format, string json)
    {
        var decoder = format.CreateDecoder();
        var updates = new List<ChatResponseUpdate>();
        // Feed multiple parameter fragments, including splits within escaped names.
        var pieces = new[] { json[..(json.Length / 2)], json[(json.Length / 2)..] };
        if (format is AnthropicMessagesFormat)
        {
            decoder.Decode("""{"type":"content_block_start","index":0,"content_block":{"type":"tool_use","id":"c","name":"probe"}}""", updates);
            foreach (var piece in pieces) decoder.Decode(JsonSerializer.Serialize(new { type = "content_block_delta", index = 0, delta = new { type = "input_json_delta", partial_json = piece } }), updates);
        }
        else if (format is OpenAiChatCompletionsFormat)
        {
            foreach (var piece in pieces) decoder.Decode(JsonSerializer.Serialize(new { choices = new[] { new { delta = new { tool_calls = new[] { new { index = 0, id = "c", function = new { name = "probe", arguments = piece } } } } } } }), updates);
        }
        else
        {
            decoder.Decode("""{"type":"response.output_item.added","output_index":0,"item":{"type":"function_call","call_id":"c","name":"probe"}}""", updates);
            foreach (var piece in pieces) decoder.Decode(JsonSerializer.Serialize(new { type = "response.function_call_arguments.delta", output_index = 0, delta = piece }), updates);
        }
        updates.AddRange(decoder.Flush());
        return updates.SelectMany(u => u.Contents.OfType<FunctionCallContent>()).Single();
    }

    private sealed class CountTool : IAgentTool
    {
        public int Executions;
        public ToolDescriptor Descriptor { get; } = new("probe", "probe", "1", "probe", JsonSerializer.SerializeToElement(new { type = "object", properties = new { }, additionalProperties = false }));
        public ToolPermission DescribePermission(JsonElement arguments) => new(ToolAccess.None, true, [], [], []);
        public ToolExecutionPlan DescribeExecution(JsonElement arguments) => ToolExecutionPlan.Serial;
        public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken) { Executions++; return ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new { ok = true }))); }
    }
    private sealed class MarkedCallClient : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("bad", "probe", null) { Exception = new JsonException("Ambiguous arguments") }]);
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
