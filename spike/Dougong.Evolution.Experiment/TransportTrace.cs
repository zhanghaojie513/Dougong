using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dougong.Evolution.Experiment;

// Observe bytes as the SDK consumes them. Do not buffer the response, log headers/URL,
// or store model text/thinking/tool arguments. This is experiment-only instrumentation.
internal sealed class TransportTraceHandler(string directory, HttpMessageHandler inner, string thinkingMode = "provider-default", bool requireAction = false, bool directed = false, bool readFirst = false) : DelegatingHandler(inner)
{
    private int _calls;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var trace = new WireTrace(Path.Combine(directory, $"transport-{Interlocked.Increment(ref _calls):D2}.json"));
        try
        {
            if (thinkingMode is not ("provider-default" or "disabled")) throw new ArgumentException("Unknown experiment thinking mode.");
            if (request.Content is { } original)
            {
                var text = await original.ReadAsStringAsync(cancellationToken);
                var body = JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException("Model request must be a JSON object.");
                if (thinkingMode == "disabled")
                {
                    body["thinking"] = new JsonObject { ["type"] = "disabled" };
                    if (requireAction)
                    {
                        if (body["tools"] is not JsonArray { Count: > 0 })
                            throw new InvalidDataException("No declared actions");
                        if (directed)
                        {
                            if (body["tools"] is not JsonArray { Count: 1 } declarations ||
                                declarations[0]?["name"]?.GetValue<string>() is not ("apply_edits" or "submit_source") &&
                                !(readFirst && declarations[0]?["name"]?.GetValue<string>() == "read_file"))
                                throw new InvalidDataException("Expected one edit or submit tool.");
                            if (readFirst && declarations[0]!["name"]!.GetValue<string>() != "submit_source")
                                body["stop_sequences"] = new JsonArray("Let me ", "```");
                            body["tool_choice"] = new JsonObject { ["type"]="tool", ["name"]=declarations[0]!["name"]!.GetValue<string>() };
                        }
                        else body["tool_choice"] = new JsonObject { ["type"] = "any" };
                    }
                    text = body.ToJsonString();
                    request.Content = new StringContent(text, Encoding.UTF8, "application/json");
                    original.Dispose();
                }
                trace.ProseStops = body["stop_sequences"]?.Deserialize<string[]>();
                trace.Request(thinkingMode, body["thinking"]?["type"]?.GetValue<string>(),
                    body["max_tokens"]?.GetValue<int>(), Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
            }
            var response = await base.SendAsync(request, cancellationToken);
            trace.Headers((int)response.StatusCode, response.Content.Headers.ContentType?.MediaType);
            response.Content = new ObservedContent(response.Content, trace);
            return response;
        }
        catch (OperationCanceledException) { trace.End("headers-cancelled"); throw; }
        catch (Exception ex) { trace.End("headers-error", ex.GetType().Name); throw; }
    }

    private sealed class ObservedContent : HttpContent
    {
        private readonly HttpContent _inner;
        private readonly WireTrace _trace;

        internal ObservedContent(HttpContent inner, WireTrace trace)
        {
            _inner = inner; _trace = trace;
            foreach (var header in inner.Headers) Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _inner.Headers.ContentLength ?? 0;
            return _inner.Headers.ContentLength.HasValue;
        }

        protected override async Task<Stream> CreateContentReadStreamAsync() =>
            new ObservedStream(await _inner.ReadAsStreamAsync(), _trace);

        protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken ct) =>
            new ObservedStream(await _inner.ReadAsStreamAsync(ct), _trace);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            await SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            using var observed = new ObservedStream(await _inner.ReadAsStreamAsync(ct), _trace);
            await observed.CopyToAsync(stream, ct);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _trace.End("disposed"); _inner.Dispose(); }
            base.Dispose(disposing);
        }
    }

    private sealed class ObservedStream(Stream inner, WireTrace trace) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            try
            {
                var read = inner.Read(buffer, offset, count);
                if (count > 0) trace.Accept(buffer.AsSpan(offset, read));
                return read;
            }
            catch (Exception ex) { trace.End("read-error", ex.GetType().Name); throw; }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try
            {
                var read = await inner.ReadAsync(buffer, cancellationToken);
                if (buffer.Length > 0) trace.Accept(buffer.Span[..read]);
                return read;
            }
            catch (OperationCanceledException) { trace.End("read-cancelled"); throw; }
            catch (Exception ex) { trace.End("read-error", ex.GetType().Name); throw; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { trace.End("disposed"); inner.Dispose(); }
            base.Dispose(disposing);
        }
    }
}

internal sealed class WireTrace(string path)
{
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly StringBuilder _line = new();
    private readonly Dictionary<string, int> _events = new(StringComparer.Ordinal);
    private readonly List<JsonElement> _usage = [];
    private bool _oversizedLine;
    private bool _ended;
    private long _bytes;
    private double _lastSave;
    private double? _headersMs, _firstByteMs, _firstFrameMs, _firstThinkingMs, _firstTextMs, _firstToolMs, _lastByteMs;
    private int? _status;
    private string? _mediaType, _stopReason, _lastEvent, _lastDelta;
    private int _malformed, _oversized, _dataFrames;
    private bool _messageStop;
    private string? _thinkingMode, _sentThinkingType, _requestBodyHash;
    private int? _requestedMaxTokens;

    internal string[]? ProseStops { get; set; }
    internal void Request(string mode, string? thinkingType, int? maxTokens, string bodyHash)
    {
        _thinkingMode = mode; _sentThinkingType = thinkingType;
        _requestedMaxTokens = maxTokens; _requestBodyHash = bodyHash;
    }

    internal void Headers(int status, string? mediaType)
    {
        _headersMs = _clock.Elapsed.TotalMilliseconds;
        _status = status; _mediaType = mediaType;
        Save("reading");
    }

    internal void Accept(ReadOnlySpan<byte> bytes)
    {
        if (_ended) return;
        if (bytes.Length == 0) { End("eof"); return; }
        _bytes += bytes.Length;
        _firstByteMs ??= _clock.Elapsed.TotalMilliseconds;
        _lastByteMs = _clock.Elapsed.TotalMilliseconds;
        var buffer = ArrayPool<char>.Shared.Rent(Encoding.UTF8.GetMaxCharCount(bytes.Length));
        try
        {
            var count = _decoder.GetChars(bytes, buffer, flush: false);
            for (var i = 0; i < count; i++)
            {
                var ch = buffer[i];
                if (ch == '\n')
                {
                    if (!_oversizedLine) Line(_line.ToString().TrimEnd('\r'));
                    _line.Clear(); _oversizedLine = false;
                }
                else if (!_oversizedLine)
                {
                    if (_line.Length >= 65536) { _oversizedLine = true; _oversized++; _line.Clear(); }
                    else _line.Append(ch);
                }
            }
        }
        finally { ArrayPool<char>.Shared.Return(buffer, clearArray: true); }
        if (_clock.Elapsed.TotalSeconds - _lastSave >= 5) Save("reading");
    }

    private void Line(string line)
    {
        if (!line.StartsWith("data:", StringComparison.Ordinal)) return;
        _dataFrames++;
        _firstFrameMs ??= _clock.Elapsed.TotalMilliseconds;
        var payload = line[5..].TrimStart();
        if (payload == "[DONE]") { _messageStop = true; return; }
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { _malformed++; return; }
            _lastEvent = String(root, "type");
            _lastDelta = root.TryGetProperty("delta", out var delta) ? String(delta, "type") : null;
            var name = (_lastEvent ?? "unknown") + ":" + (_lastDelta ?? "");
            if (_events.Count < 128 || _events.ContainsKey(name)) _events[name] = _events.GetValueOrDefault(name) + 1;
            if (_lastDelta == "thinking_delta") _firstThinkingMs ??= _clock.Elapsed.TotalMilliseconds;
            if (_lastDelta == "text_delta") _firstTextMs ??= _clock.Elapsed.TotalMilliseconds;
            if (_lastDelta == "input_json_delta") _firstToolMs ??= _clock.Elapsed.TotalMilliseconds;
            if (_lastEvent == "content_block_start" && root.TryGetProperty("content_block", out var block)
                && String(block, "type") == "tool_use") _firstToolMs ??= _clock.Elapsed.TotalMilliseconds;
            if (_lastEvent == "message_stop") _messageStop = true;
            if (delta.ValueKind == JsonValueKind.Object) _stopReason = String(delta, "stop_reason") ?? _stopReason;
            if (root.TryGetProperty("usage", out var usage)) Usage(usage);
            if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object
                && message.TryGetProperty("usage", out usage)) Usage(usage);
        }
        catch (JsonException) { _malformed++; }
    }

    private static string? String(JsonElement element, string key) => element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? (value.GetString() is { } text ? text[..Math.Min(text.Length, 64)] : null) : null;

    private void Usage(JsonElement usage)
    {
        if (usage.ValueKind != JsonValueKind.Object || _usage.Count >= 32) return;
        // Numbers only: never retain arbitrary response data inside a usage object.
        var values = usage.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Number &&
            p.Name is "input_tokens" or "output_tokens" or "cache_read_input_tokens" or "cache_creation_input_tokens")
            .ToDictionary(p => p.Name, p => p.Value.Clone());
        _usage.Add(JsonSerializer.SerializeToElement(values));
    }

    internal void End(string reason, string? errorType = null)
    {
        if (_ended) return;
        _ended = true;
        if (_line.Length > 0 && !_oversizedLine) Line(_line.ToString().TrimEnd('\r'));
        Save(reason == "disposed" && (_messageStop || _stopReason is not null) ? "disposed-after-terminal" : reason, errorType);
    }

    private void Save(string end, string? errorType = null)
    {
        _lastSave = _clock.Elapsed.TotalSeconds;
        var record = new
        {
            Schema = "evolution-transport.v1", StartedAt = _startedAt, HttpStatus = _status, MediaType = _mediaType,
            ProseStops, ThinkingMode = _thinkingMode, SentThinkingType = _sentThinkingType, RequestedMaxTokens = _requestedMaxTokens, RequestBodyHash = _requestBodyHash,
            End = end, ErrorType = errorType, ElapsedMs = _clock.Elapsed.TotalMilliseconds,
            HeadersMs = _headersMs, FirstByteMs = _firstByteMs, FirstFrameMs = _firstFrameMs,
            FirstThinkingMs = _firstThinkingMs, FirstTextMs = _firstTextMs, FirstToolMs = _firstToolMs,
            LastByteMs = _lastByteMs, Bytes = _bytes, DataFrames = _dataFrames, EventCounts = _events,
            LastEvent = _lastEvent, LastDelta = _lastDelta, StopReason = _stopReason,
            HasTerminalSignal = _messageStop || _stopReason is not null,
            MalformedFrames = _malformed, OversizedLines = _oversized, UsageSnapshots = _usage,
        };
        File.WriteAllText(path, JsonSerializer.Serialize(record, Program.Json));
    }
}
