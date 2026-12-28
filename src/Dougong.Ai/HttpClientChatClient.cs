using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dougong.Agent;
using Microsoft.Extensions.AI;

namespace Dougong.Ai;

/// <summary>
/// 把一个 <see cref="IChatWireFormat"/> 接到 HTTP 上，得到可用的 <see cref="IChatClient"/>。
/// </summary>
/// <remarks>
/// 只有传输与流解析在这里；协议形状全在 <see cref="IChatWireFormat"/> 里。
/// 这样同一份传输代码服务三种协议，而协议差异各自独立、可单独做确定性校验。
/// <para>
/// 不做重试、不做多模态、不做熔断：这些不属于 M1 的连接器职责，
/// 加进来只会让"失败必须可见"这条约束变得模糊。
/// </para>
/// </remarks>
public sealed class HttpClientChatClient : IChatClient
{
    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string _apiKey;
    private readonly string _model;
    private readonly IChatWireFormat _format;

    public HttpClientChatClient(
        string baseUrl, string apiKey, string model,
        IChatWireFormat format, HttpClient? http = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        ArgumentNullException.ThrowIfNull(format);

        _baseUrl = baseUrl.TrimEnd('/');
        _apiKey = apiKey;
        _model = model;
        _format = format;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
    }

    /// <summary>本连接器使用的协议。</summary>
    public ChatProtocol Protocol => _format.Protocol;

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        // 非流式只是"把流全部收集起来"：这样两种调用路径共用同一套解析，
        // 不会出现流式正确、非流式漏字段的双实现漂移。
        var contents = new List<AIContent>();
        UsageDetails? usage = null;
        ChatFinishReason? finish = null;
        AdditionalPropertiesDictionary? metadata = null;

        await foreach (var update in GetStreamingResponseAsync(messages, options, cancellationToken)
            .ConfigureAwait(false))
        {
            if (update.FinishReason is { } reason) finish = reason;
            if (update.AdditionalProperties is { } properties) metadata = properties;
            foreach (var content in update.Contents)
            {
                // 用量走标准的 UsageContent，而不是自定义附加属性：
                // M.E.AI 的中间件与 ChatResponse 聚合都识别 UsageContent，
                // 自定义键对它们不可见。
                if (content is UsageContent usageContent)
                    usage = usageContent.Details;
                else
                    contents.Add(content);
            }
        }

        var message = new ChatMessage(ChatRole.Assistant, contents);
        return new ChatResponse(message) { Usage = usage, FinishReason = finish, ModelId = _model, AdditionalProperties = metadata };
    }

    /// <summary>Maximum interval without a complete SSE payload. Caller deadlines remain authoritative.</summary>
    public TimeSpan StreamIdleTimeout {get;init;}=TimeSpan.FromMinutes(5);

    private sealed class Progress
    {
        internal readonly System.Diagnostics.Stopwatch Clock=System.Diagnostics.Stopwatch.StartNew();
        internal string Stage="headers";
        internal long? Headers,First,Last;
        internal int Payloads,Thinking;
        internal bool Terminal;
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if(StreamIdleTimeout<=TimeSpan.Zero || StreamIdleTimeout>TimeSpan.FromDays(1))
            throw new ArgumentOutOfRangeException(nameof(StreamIdleTimeout));
        var progress=new Progress();
        using var idle=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await using var events=StreamCore(messages,options,progress,idle,idle.Token).GetAsyncEnumerator();
        while(true)
        {
            bool next;
            try
            {
                if(progress.Headers!=null)idle.CancelAfter(StreamIdleTimeout);
                next=await events.MoveNextAsync().ConfigureAwait(false);
                idle.CancelAfter(Timeout.InfiniteTimeSpan);
            }
            catch(Exception ex)
            {
                var now=progress.Clock.ElapsedMilliseconds;
                var data=ex.Data;
                data["dougong.sse.stage"]=progress.Stage;
                data["dougong.sse.elapsedMs"]=now;
                data["dougong.sse.headersMs"]=progress.Headers;
                data["dougong.sse.firstPayloadMs"]=progress.First;
                data["dougong.sse.quietMs"]=now-(progress.Last??progress.Headers??0);
                data["dougong.sse.payloadCount"]??=progress.Payloads;
                data["dougong.sse.thinking"]??=progress.Thinking;
                data["dougong.sse.terminal"]??=progress.Terminal;
                data["dougong.sse.reason"]??=cancellationToken.IsCancellationRequested?"cancelled":
                    idle.IsCancellationRequested?"idle_timeout":ex switch
                    {
                        OperationCanceledException=>"http_timeout",
                        HttpIOException io=>"transport_"+io.HttpRequestError,
                        HttpRequestException request=>"http_"+request.HttpRequestError,
                        IOException=>"transport_error",
                        _=>"protocol_error"
                    };
                throw;
            }
            if(!next)yield break;
            yield return events.Current;
        }
    }

    private async IAsyncEnumerable<ChatResponseUpdate> StreamCore(IEnumerable<ChatMessage> messages,
        ChatOptions? options,Progress progress,CancellationTokenSource idle,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var body = _format.BuildBody(_model, [.. messages], options, stream: true);
        using var request = CreateRequest(body);
        using var response = await _http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        progress.Headers=progress.Clock.ElapsedMilliseconds;
        progress.Stage=response.IsSuccessStatusCode?"first_payload":"http_status";
        idle.CancelAfter(StreamIdleTimeout);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false);

            var snippet = error[..Math.Min(400, error.Length)];

            // **必须先判溢出，再抛通用 HTTP 错误。**
            //
            // 溢出是最有希望自动恢复的一类失败：压缩一次就能继续。
            // 若在这里统一抛 HttpRequestException，上层只能看到"400"，
            // 不知道该压还是该报错——而压错一次是有损的（历史被摘要替换）。
            //
            // 识别依据是响应体文本而不是状态码：400 也可能是 schema 错误。
            if (ContextOverflowDetector.IsContextOverflow(error))
            {
                throw new ContextOverflowException(
                    $"provider 判定上下文超限（HTTP {(int)response.StatusCode}）：{snippet}",
                    providerError: new HttpRequestException(
                        $"provider 返回 {(int)response.StatusCode}：{snippet}",
                        inner: null,
                        response.StatusCode));
            }

            // **必须把 StatusCode 传进构造**，不能只写进消息文本。
            // 消息文本要靠正则解析才能取状态码，而解析会失败——
            // 上游任何一处改措辞，失败分类就静默退化成 Unknown。
            // .NET 的 HttpRequestException 有专门的 StatusCode 属性，用它。
            var failure = new HttpRequestException(
                $"provider 返回 {(int)response.StatusCode}：{snippet}",
                inner: null,
                response.StatusCode);

            // **把 Retry-After 带上去**：provider 知道自己的限流窗口有多长，
            // 我们的本地退避只是猜。这条信息只有在异常上才传得到重试策略那里。
            //
            // 放在 Data 里而不是自定义异常类型：Agent 层不依赖 Ai 层
            // （依赖方向是 Ai → Agent），所以只能通过 BCL 的 Data 传递。
            // 键名用 Agent 层的公开常量，避免两边字符串写岔——写岔不会报错，
            // 只会静默退回本地退避，那种 bug 很难发现。
            if (ReadRetryAfter(response) is { } retryAfter)
                failure.Data[RetryClassifier.ProviderDelayKey] = retryAfter;

            throw failure;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var decoder = _format.CreateDecoder();
        var updates = new List<ChatResponseUpdate>();

        // 诊断用的两个计数：看到了多少条 SSE 负载、其中多少条解出了内容。
        //
        // **没有它们就无法区分"模型没说话"与"我们解析不了"**——两种情况
        // 都是零个 update，但前者正常、后者是协议层缺陷。
        // 实测过：provider 返回 200 + 一坨 HTML（网关错误页）时，
        // 这里静默走完，账目记成成功，用户看到空回复而无从判断原因。
        var payloadCount = 0;
        var decodedContentCount = 0;
        var sawTerminalSignal = false;

        await foreach (var payload in ReadPayloads(reader, cancellationToken).ConfigureAwait(false))
        {
            idle.CancelAfter(StreamIdleTimeout);
            progress.Last=progress.Clock.ElapsedMilliseconds;
            progress.First??=progress.Last;
            progress.Stage="stream";
            if (payload.Trim() == "[DONE]") { progress.Terminal=sawTerminalSignal=true; break; }

            progress.Payloads=++payloadCount;
            updates.Clear();
            decoder.Decode(payload, updates);
            progress.Thinking=decoder.ThinkingDeltaCount;
            progress.Terminal=decoder.IsTerminal;
            foreach (var update in updates) yield return update;
            decodedContentCount += updates.Count;
            if (decoder.IsTerminal) { sawTerminalSignal = true; break; }
        }

        // A partially received tool argument can still parse as valid JSON.
        // Never flush it into a required call on an unterminated stream.
        if (options?.ToolMode is RequiredChatToolMode && !sawTerminalSignal && payloadCount > 0)
        {
            var incomplete = WireFailure(payloadCount, "Required tool stream ended without a terminal signal.");
            incomplete.Data["dougong.sse.terminal"] = false;
            incomplete.Data["dougong.sse.thinking"] = decoder.ThinkingDeltaCount;
            incomplete.Data["dougong.sse.reason"] = "missing_terminal";
            throw incomplete;
        }
        var flushed = decoder.Flush();
        foreach (var update in flushed) yield return update;
        decodedContentCount += flushed.Count;

        // Terminal facts must reach standard middleware, including when later validation rejects an empty response.
        // This update carries no assistant text or tool calls and never changes the request's output limit.
        if (sawTerminalSignal || decoder.IsTerminal)
        {
            var raw = decoder.StopReason;
            ChatFinishReason? finish = raw switch
            {
                "max_tokens" or "length" => ChatFinishReason.Length,
                "tool_use" or "tool_calls" => ChatFinishReason.ToolCalls,
                "end_turn" or "stop" or "stop_sequence" => ChatFinishReason.Stop,
                "content_filter" => ChatFinishReason.ContentFilter,
                null => null,
                _ => new ChatFinishReason(raw),
            };
            int? requested = null;
            foreach (var name in new[] { "max_tokens", "max_output_tokens", "max_completion_tokens" })
                if (body[name] is JsonValue value && value.TryGetValue<int>(out var limit)) { requested = limit; break; }
            yield return new ChatResponseUpdate(ChatRole.Assistant, decoder.Usage is { } terminalUsage ? [new UsageContent(terminalUsage)] : [])
            {
                ModelId = _model, FinishReason = finish,
                AdditionalProperties = new() { ["dougong.stop-reason"] = raw, ["dougong.terminal-signal"] = true,
                    ["dougong.maximum-output-tokens"] = requested, ["dougong.protocol"] = Protocol.ToString() },
            };
        }

        // **一条 SSE 负载都没看到** 且没有终结信号 ⇒ 响应体不是 SSE。
        // 常见的 200 + HTML 错误页、被中间设备改写的响应都属于这一类。
        // 有终结信号时允许零内容（模型确实可以什么都不说）。
        if (payloadCount == 0 && !sawTerminalSignal && decoder.Usage is null)
        {
            throw WireFailure(payloadCount,
                "响应体里没有任何 SSE 数据帧，也没有终结信号——"
                + "这不是本协议的有效响应。常见原因：网关返回了 HTML 错误页、"
                + "代理改写了响应、或端点路径指向了非流式接口。"
                + "（HTTP 状态码是 200，所以不会走状态码错误分支。）");
        }

        // A metered, terminal output limit is a rejected attempt. The caller
        // already received Length and usage above. Do not manufacture a tool call.
        if (decodedContentCount == 0 && options?.ToolMode is RequiredChatToolMode && sawTerminalSignal &&
            decoder.StopReason is "max_tokens" or "length" &&
            decoder.Usage is { InputTokenCount: >= 0, OutputTokenCount: >= 0, TotalTokenCount: > 0 })
            yield break;

        if (payloadCount > 0 && decodedContentCount == 0)
        {
            var detail = decoder.StopReason switch
            {
                "max_tokens" or "length" => "已达到输出上限。",
                null when !sawTerminalSignal => "未收到终止信号。",
                _ => "已收到终止信号。",
            };
            var failure = WireFailure(payloadCount,
                $"收到 {payloadCount} 条 SSE 数据帧，其中 {decoder.ThinkingDeltaCount} 条 thinking_delta，"
                + $"未解析出正文或工具调用。{detail}");
            failure.Data["dougong.sse.terminal"] = sawTerminalSignal;
            failure.Data["dougong.sse.thinking"] = decoder.ThinkingDeltaCount;
            failure.Data["dougong.sse.reason"] = decoder.StopReason switch
            {
                "max_tokens" or "length" => "output_limit",
                _ when !sawTerminalSignal => "missing_terminal",
                _ => "empty_response"
            };
            if (decoder.Usage is { InputTokenCount: >= 0, OutputTokenCount: >= 0, TotalTokenCount: > 0 } bill
                && sawTerminalSignal)
                failure.Data["dougong.sse.tokens"] = bill.TotalTokenCount.Value;
            throw failure;
        }

        if (!sawTerminalSignal && !decoder.IsTerminal && decoder.Usage is { } usage)
        {
            // 用量用标准的 UsageContent 承载：M.E.AI 的聚合与中间件认这个类型，
            // 自定义附加属性对它们不可见，账目会静默丢失。
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(usage)]);
        }
    }

    private static InvalidWireResponseException WireFailure(int count, string message)
    {
        var error = new InvalidWireResponseException(message);
        error.Data["dougong.sse.payloadCount"] = count;
        return error;
    }

    // A data field may omit the space after the colon. Join partial JSON
    // objects until the event boundary. Some providers omit blank lines
    // between complete objects, so dispatch those immediately.
    private static async IAsyncEnumerable<string> ReadPayloads(
        StreamReader reader, [EnumeratorCancellation] CancellationToken ct)
    {
        StringBuilder? pending = null;
        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (line.Length == 0)
            {
                if (pending != null) yield return pending.ToString();
                pending = null;
                continue;
            }
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            var value = line.StartsWith("data: ", StringComparison.Ordinal) ? line[6..] : line[5..];
            if (pending != null)
            {
                pending.Append('\n').Append(value);
                if (pending.Length > 16 * 1024 * 1024)
                    throw new InvalidWireResponseException("SSE event exceeds 16 MiB.");
                continue;
            }
            if (string.IsNullOrWhiteSpace(value)) continue;
            if (value.TrimStart().StartsWith('{') && !CompleteObject(value))
                pending = new StringBuilder(value);
            else
                yield return value;
        }
        if (pending != null) yield return pending.ToString();
    }

    private static bool CompleteObject(string value)
    {
        try { using var json = JsonDocument.Parse(value); return true; }
        catch (JsonException) { return false; }
    }

    /// <summary>
    /// 读 <c>Retry-After</c> 响应头，转成等待时长。
    /// </summary>
    /// <remarks>
    /// <b>两种格式都要认</b>（RFC 9110 §10.2.3）：秒数（<c>Retry-After: 30</c>）
    /// 与 HTTP-date（<c>Retry-After: Wed, 21 Oct 2015 07:28:00 GMT</c>）。
    /// 只认一种会让另一半 provider 的建议静默失效。
    /// <para>
    /// <b>解析不了就返回 null，不猜</b>：退回本地退避是安全的默认。
    /// 猜一个值会让程序在错误的时刻重发，正好撞在限流窗口上。
    /// </para>
    /// <para>
    /// <b>HTTP-date 已经过去时返回零</b>：那表示"可以立刻重试"，
    /// 而负值没有意义（上层会把非正值当作"没有建议"）。
    /// </para>
    /// </remarks>
    private static TimeSpan? ReadRetryAfter(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Retry-After", out var values)) return null;

        var raw = values.FirstOrDefault()?.Trim();
        if (string.IsNullOrEmpty(raw)) return null;

        // 秒数形态。
        if (int.TryParse(raw, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var seconds))
        {
            return seconds > 0 ? TimeSpan.FromSeconds(seconds) : null;
        }

        // HTTP-date 形态。
        if (DateTimeOffset.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var when))
        {
            var wait = when - DateTimeOffset.UtcNow;
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }

        return null;
    }

    private HttpRequestMessage CreateRequest(JsonObject body)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Post, $"{_baseUrl}{_format.RelativePath}")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        _format.ApplyHeaders(request, _apiKey);
        return request;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() => _http.Dispose();
}
