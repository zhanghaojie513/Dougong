using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dougong.Agent;
using Microsoft.Extensions.AI;

namespace Dougong.Ai;

/// <summary>Anthropic <c>/v1/messages</c> 线格式。</summary>
/// <remarks>
/// 与 chat-completions 的结构差异（因此不能共用实现）：
/// <list type="bullet">
/// <item>system 提示是顶层 <c>system</c> 字段，不能混进 messages</item>
/// <item>工具声明是 <c>tools[].input_schema</c>，不套 <c>function</c> 层</item>
/// <item>工具调用是 content block（<c>tool_use</c>），不是并行数组</item>
/// <item>工具结果回填为 <c>user</c> 消息里的 <c>tool_result</c> block，<b>不是</b>独立的 tool 角色</item>
/// <item>流式参数是 <c>input_json_delta.partial_json</c>，按 <c>index</c> 拼接</item>
/// <item>终结信号只在 <c>message_delta.stop_reason</c>，不是每个 chunk</item>
/// </list>
/// </remarks>
public sealed class AnthropicMessagesFormat : IChatWireFormat
{
    private const string AnthropicVersion = "2023-06-01";

    private readonly string _messagesPath;
    private readonly bool _adaptiveThinking;

    /// <param name="messagesPath">
    /// messages 端点的相对路径。多数实现是 <c>/v1/messages</c>；
    /// DeepSeek 把 Anthropic 兼容层挂在 <c>/anthropic/v1/messages</c>，需显式传入。
    /// </param>
    public AnthropicMessagesFormat(string messagesPath = "/v1/messages")
        : this(messagesPath, adaptiveThinking: false)
    {
    }

    /// <param name="messagesPath">同单参数重载。</param>
    /// <param name="adaptiveThinking">
    /// 该模型是否用自适应思考（<c>thinking: {type:"adaptive"}</c> + <c>output_config.effort</c>）。
    /// false 时用预算制（<c>thinking: {type:"enabled", budget_tokens}</c>）。
    /// <para>
    /// <b>两种形态不能混用</b>：把档位词当预算发过去会 400（字符串给整数字段），
    /// 把预算当档位发过去也会 400（未知的 effort 值）。
    /// </para>
    /// </param>
    public AnthropicMessagesFormat(string messagesPath, bool adaptiveThinking)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messagesPath);
        _messagesPath = messagesPath;
        _adaptiveThinking = adaptiveThinking;
    }

    public ChatProtocol Protocol => ChatProtocol.AnthropicMessages;

    public string RelativePath => _messagesPath;

    public void ApplyHeaders(HttpRequestMessage request, string apiKey)
    {
        request.Headers.Add("x-api-key", apiKey);
        request.Headers.Add("anthropic-version", AnthropicVersion);
    }

    public JsonObject BuildBody(
        string model, IReadOnlyList<ChatMessage> messages, ChatOptions? options, bool stream)
    {
        var systemParts = new List<string>();
        var array = new JsonArray();

        foreach (var message in messages)
        {
            if (message.Role == ChatRole.System)
            {
                if (message.Text is { Length: > 0 } systemText) systemParts.Add(systemText);
                continue;
            }

            if (message.Role == ChatRole.Tool) { AppendToolResult(array, message); continue; }

            var item = new JsonObject
            {
                ["role"] = message.Role == ChatRole.Assistant ? "assistant" : "user",
            };

            var calls = message.Contents.OfType<FunctionCallContent>().ToList();
            if (calls.Count > 0)
            {
                var blocks = new JsonArray();
                if (message.Text is { Length: > 0 } assistantText)
                    blocks.Add(new JsonObject { ["type"] = "text", ["text"] = assistantText });

                foreach (var call in calls)
                {
                    blocks.Add(new JsonObject
                    {
                        ["type"] = "tool_use",
                        ["id"] = call.CallId,
                        ["name"] = call.Name,
                        ["input"] = ToInputNode(call.Arguments),
                    });
                }

                item["content"] = blocks;
            }
            else
            {
                item["content"] = message.Text ?? string.Empty;
            }

            array.Add(item);
        }

        var body = new JsonObject
        {
            ["model"] = model,
            // 输出上限：以前硬编码 4096，无法调整（G13）。
            // 未指定时沿用 4096 保持已验证端点的行为。
            ["max_tokens"] = options?.MaxOutputTokens ?? 4096,
            ["messages"] = array,
            ["stream"] = stream,
        };

        if (systemParts.Count > 0)
            body["system"] = string.Join("\n", systemParts);

        var declarations = options.ReadToolDeclarations();
        if (declarations.Count > 0)
        {
            var tools = new JsonArray();
            foreach (var tool in declarations)
            {
                tools.Add(new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["input_schema"] = ToolDeclarations.ToSchemaNode(tool),
                });
            }

            body["tools"] = tools;
        }

        // 推理强度：Anthropic 的结构与 OpenAI 兼容族完全不同
        // （thinking 对象 + output_config，不是扁平字段），所以走单独的方法。
        // 没配档位时整块不发——Anthropic 没有 "disabled" 值，
        // 不发 thinking 就是不思考。
        ThinkingParameters.ApplyAnthropic(
            body, ReadReasoningEffort(options), _adaptiveThinking);

        // Extended thinking is incompatible with forced tool selection.
        if (body["thinking"] is null && options?.ToolMode is RequiredChatToolMode { RequiredFunctionName: { } required }
            && declarations.Any(t => t.Name == required))
        {
            var choice = new JsonObject { ["type"] = "tool", ["name"] = required };
            if (options.AllowMultipleToolCalls == false) choice["disable_parallel_tool_use"] = true;
            body["tool_choice"] = choice;
        }
        return body;
    }

    /// <summary>从 <see cref="ChatOptions"/> 读中性键形式的推理档位。</summary>
    private static string? ReadReasoningEffort(ChatOptions? options) =>
        options?.AdditionalProperties is { } props
        && props.TryGetValue(AgentPropertyKeys.ReasoningEffort, out var value)
            ? value?.ToString()
            : null;

    /// <summary>
    /// 工具结果必须作为 <c>user</c> 消息的 <c>tool_result</c> block 回填。
    /// 早期实现直接套用 OpenAI 的独立 tool 角色，Anthropic 端会拒绝整轮请求。
    /// </summary>
    private static void AppendToolResult(JsonArray array, ChatMessage message)
    {
        var callId = message.AdditionalProperties is { } props
            && props.TryGetValue("tool_call_id", out var id) ? id?.ToString() ?? string.Empty
            : string.Empty;

        var block = new JsonObject
        {
            ["type"] = "tool_result",
            ["tool_use_id"] = callId,
            ["content"] = message.Text ?? string.Empty,
        };

        // 相邻的工具结果合并进同一条 user 消息，这是 Anthropic 期望的形状。
        if (array.Count > 0
            && array[^1] is JsonObject last
            && last["role"]?.GetValue<string>() == "user"
            && last["content"] is JsonArray existing
            && existing.Count > 0
            && existing[0]?["type"]?.GetValue<string>() == "tool_result")
        {
            existing.Add(block);
            return;
        }

        array.Add(new JsonObject
        {
            ["role"] = "user",
            ["content"] = new JsonArray(block),
        });
    }

    private static JsonNode ToInputNode(IDictionary<string, object?>? arguments) =>
        arguments is null
            ? new JsonObject()
            : JsonNode.Parse(WireFormatHelpers.SerializeArguments(arguments)) ?? new JsonObject();

    public ChatStreamDecoder CreateDecoder() => new Decoder();

    private sealed class Decoder : ChatStreamDecoder
    {
        // index -> (id, name, 参数片段)；tool_use 块用 index 标识，不是 tool_calls[].index。
        private readonly Dictionary<int, (string Id, string Name, string? Initial, System.Text.StringBuilder Args)> _blocks = [];

        public override void Decode(string payload, List<ChatResponseUpdate> updates)
        {
            JsonNode? evt;
            try { evt = JsonNode.Parse(payload); }
            catch (JsonException) { return; }
            if (evt is null) return;

            switch (evt["type"]?.GetValue<string>())
            {
                case "message_start":
                    Usage = ReadUsage(evt["message"]?["usage"]);
                    break;

                case "content_block_start":
                {
                    if (evt["index"] is not { } indexNode) break;
                    var index = indexNode.GetValue<int>();
                    var block = evt["content_block"];
                    if (block?["type"]?.GetValue<string>() == "tool_use")
                    {
                        _blocks[index] = (
                            block["id"]?.GetValue<string>() ?? string.Empty,
                            block["name"]?.GetValue<string>() ?? string.Empty,
                            block["input"]?.ToJsonString(),
                            new System.Text.StringBuilder());
                    }

                    break;
                }

                case "content_block_delta":
                {
                    if (evt["index"] is not { } indexNode) break;
                    var index = indexNode.GetValue<int>();
                    var delta = evt["delta"];
                    switch (delta?["type"]?.GetValue<string>())
                    {
                        case "thinking_delta":
                            ThinkingDeltaCount++;
                            break;

                        case "text_delta":
                            if (delta!["text"]?.GetValue<string>() is { Length: > 0 } text)
                                updates.Add(new ChatResponseUpdate(ChatRole.Assistant, text));
                            break;

                        case "input_json_delta":
                            // 参数是原始 JSON 片段，按 index 拼接，到终结才解析。
                            if (_blocks.TryGetValue(index, out var pending)
                                && delta!["partial_json"]?.GetValue<string>() is { } fragment)
                            {
                                pending.Args.Append(fragment);
                                _blocks[index] = pending;
                            }

                            break;
                    }

                    break;
                }

                case "message_delta":
                {
                    if (evt["delta"]?["stop_reason"]?.GetValue<string>() is { } reason
                        && WireFormatHelpers.IsTerminalReason(reason))
                    {
                        IsTerminal = true;
                        StopReason = reason;
                    }
                    if (ReadUsage(evt["usage"]) is { } usage)
                    {
                        // Anthropic splits input usage into message_start and output usage into message_delta.
                        // A missing field is not zero and must not erase an earlier provider snapshot.
                        var input = usage.InputTokenCount ?? Usage?.InputTokenCount;
                        var cache = usage.CachedInputTokenCount ?? Usage?.CachedInputTokenCount;
                        var extra = usage.AdditionalCounts ?? Usage?.AdditionalCounts;
                        Usage = new UsageDetails
                        {
                            InputTokenCount = input,
                            OutputTokenCount = usage.OutputTokenCount ?? Usage?.OutputTokenCount,
                            CachedInputTokenCount = cache,
                            AdditionalCounts = extra,
                            TotalTokenCount = WireTokenTotal.Resolve(usage.TotalTokenCount, input, usage.OutputTokenCount,
                                cache, extra?.GetValueOrDefault("anthropic.cache_creation_input_tokens")),
                        };
                    }
                    break;
                }
            }
        }

        public override IReadOnlyList<ChatResponseUpdate> Flush()
        {
            if (_blocks.Count == 0) return [];

            var contents = new List<AIContent>();
            foreach (var block in _blocks.Values)
            {
                // Some compatible providers put complete arguments in the
                // opening block. Never combine two conflicting argument sources.
                if (block.Args.Length > 0 && block.Initial is not (null or "{}"))
                    contents.Add(new FunctionCallContent(block.Id, block.Name, null)
                        { Exception = new JsonException("Conflicting tool argument sources.") });
                else
                    contents.Add(WireFormatHelpers.CreateFunctionCall(block.Id, block.Name,
                        block.Args.Length > 0 ? block.Args.ToString() : block.Initial));
            }

            _blocks.Clear();
            return [new ChatResponseUpdate(ChatRole.Assistant, contents)];
        }

        private static UsageDetails? ReadUsage(JsonNode? usage) => usage is null
            ? null
            : new UsageDetails
            {
                TotalTokenCount = usage["total_tokens"]?.GetValue<long>(),
                InputTokenCount = usage["input_tokens"]?.GetValue<long>(),
                OutputTokenCount = usage["output_tokens"]?.GetValue<long>(),
                CachedInputTokenCount = usage["cache_read_input_tokens"]?.GetValue<long>(),
                AdditionalCounts = usage["cache_creation_input_tokens"] is { } creation
                    ? new AdditionalPropertiesDictionary<long> { ["anthropic.cache_creation_input_tokens"] = creation.GetValue<long>() } : null,
            };
    }
}
