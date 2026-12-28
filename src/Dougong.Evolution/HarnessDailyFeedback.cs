using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dougong.Agent;

namespace Dougong.Evolution;

/// <summary>Local diagnostic signals only. No message bodies, paths, arguments or replay authorization.</summary>
public sealed record HarnessDailyFeedback(string Check, string Verdict, string FollowUp,
    int ToolCalls, int ToolFailures, int Retries, int Truncations, bool UsageComplete, int Writes, int CommandSuccesses, int CommandFailures);

internal sealed class DailyEvaluator
{
    private readonly StringBuilder answer = new();
    private bool overflow;
    private int calls, lookups, failures, retries, writes, successfulCommands, failedCommands;
    private string? readId, readPath, contents, command, commandId, writeId, writePath, written;
    private int? exitCode;
    private bool writeConfirmed, readAfterWrite;
    private static string? Argument(JsonElement args, string key) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var v) &&
        v.ValueKind == JsonValueKind.String && v.GetString() is { Length: <= 65536 } text ? text : null;

    internal void Observe(AgentEvent item)
    {
        switch (item)
        {
            case AgentEvent.TextDelta text when !overflow:
                if (text.Text.Length > 65536 - answer.Length) overflow = true;
                else answer.Append(text.Text);
                break;
            case AgentEvent.RetryScheduled:
                retries++;
                break;
            case AgentEvent.ToolCallRequested request:
                calls++;
                if (request.ToolId is "glob" or "list_directory") lookups++;
                answer.Clear();
                overflow = false;
                if (request.ToolId == "shell" && request.Arguments.ValueKind == JsonValueKind.Object &&
                    (!request.Arguments.TryGetProperty("args", out var args) || args.ValueKind == JsonValueKind.Array && args.GetArrayLength() == 0))
                {
                    command = Argument(request.Arguments, "command");
                    commandId = request.InvocationId;
                }
                if (request.ToolId == "write_file")
                {
                    writeId = request.InvocationId;
                    writePath = Argument(request.Arguments, "path");
                    written = Argument(request.Arguments, "content");
                    writeConfirmed = false;
                    contents = null;
                }
                if (request.ToolId == "read_file" && request.Arguments.ValueKind == JsonValueKind.Object &&
                    request.Arguments.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String)
                {
                    readAfterWrite = writeConfirmed;
                    readId = request.InvocationId;
                    readPath = path.GetString();
                    contents = null;
                }
                break;
            case AgentEvent.ToolCallCompleted c:
                var result = c.Result;
                if (result.Outcome != ToolCallOutcome.Succeeded) { failures++; break; }
                if (result.Result?.Content is { ValueKind: JsonValueKind.Object } payload)
                {
                    if (payload.TryGetProperty("error", out var error) && error.ValueKind is not (JsonValueKind.Null or JsonValueKind.False))
                    { failures++; break; }
                    if (result.ToolId == "write_file" && payload.TryGetProperty("version", out var version) &&
                        version.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(version.GetString()))
                    {
                        writes++;
                        writeConfirmed = writeId == result.InvocationId && writePath != null && written != null &&
                            Argument(payload, "path") == writePath;
                    }
                    if (result.ToolId is "shell" or "shell_session" && (payload.TryGetProperty("exitCode", out var exit) || payload.TryGetProperty("exit_code", out exit)) &&
                        exit.ValueKind == JsonValueKind.Number && exit.TryGetInt32(out var code))
                    {
                        if (result.InvocationId == commandId && result.ToolId == "shell") exitCode = code;
                        if (code == 0) successfulCommands++;
                        else { failedCommands++; failures++; }
                    }
                }
                if (result.ToolId == "read_file" && result.InvocationId == readId &&
                    result.Result?.Content is { ValueKind: JsonValueKind.Object } data &&
                    (!data.TryGetProperty("path", out _) || Argument(data, "path") == readPath) &&
                    data.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                {
                    var value = content.GetString()!;
                    if (value.StartsWith("文件不存在：", StringComparison.Ordinal)) failures++;
                    else if (value.Length <= 65536 && !value.Contains("[已截断：", StringComparison.Ordinal)) contents = value;
                }
                break;
        }
    }

    private const RegexOptions Flags = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    private static readonly Regex CorrectionRegex = new(@"^(?:不对|错了|回答错了|你弄错了|上次回答有误|这不对|wrong\b|incorrect\b)", Flags, RegexTimeout);
    private static readonly Regex RetryRegex = new(@"^(?:再试一次|重试|重新回答|再来一次|try again\b)", Flags, RegexTimeout);
    private static readonly Regex RunCommandRegex = new(@"^(?:请)?(?:执行|运行)\s*([^，,\n]+)[，,]\s*只(?:输出|返回|回复)退出码[。.]?$", Flags, RegexTimeout);
    private static readonly Regex WriteReadbackRegex = new(@"^(?:请)?将[“「]([^”」\n]+)[”」]写入\s*([^\s，,。]+)[，,]然后读取该文件确认[。.]?$", Flags, RegexTimeout);
    private static readonly Regex FileEvidenceRegex = new(@"^(?:请)?(?:读取|打开|查看)\s*([^\s，,。]+)\s*[，,]\s*只(?:返回|输出|回复)\s*(?:第([1-9][0-9]{0,4})行(?:的内容)?|([A-Za-z_][A-Za-z_0-9.-]*)\s*字段的值)[。.]?$", Flags, RegexTimeout);
    private static readonly Regex ExactLiteralRegex = new(@"^(?:请)?只(?:回复|输出|返回)[：:]\s*([^\r\n]+)$", Flags, RegexTimeout);
    private static readonly Regex JsonShapeRegex = new(@"(?:^|[，。；,;\n])\s*(?:请)?只(?:输出|返回)\s*(?:JSON|json)\s*(对象|数组)[。.]?$", Flags, RegexTimeout);

    internal HarnessDailyFeedback Finish(AgentRunRequest request, HarnessLiveObservation row)
    {
        var input = request.UserInput.Length <= 16384 ? request.UserInput.Trim() : "";
        var follow = !request.History.Any(x => x.Role == AgentRole.Assistant) ? "none" :
            CorrectionRegex.IsMatch(input) ? "correction" :
            RetryRegex.IsMatch(input) ? "retry" :
            request.History.LastOrDefault(x => x.Role == AgentRole.User)?.Content.Trim() == input && input.Length > 0 ? "repeat" : "none";
        var truncations = row.ModelRequests.Count(x => x.FinishReason == "length");
        var metered = row.ModelRequests.Count > 0 && row.ModelRequests.All(x => x.StreamCompleted &&
            x.InputTokens is >= 0 && x.OutputTokens is >= 0 && x.TotalTokens is > 0);
        HarnessDailyFeedback End(string check, string verdict) =>
            new(check, verdict, follow, calls, failures, retries, truncations, metered, writes, successfulCommands, failedCommands);
        if (row.Cancelled || row.NativeOutcome == AgentRunOutcome.Cancelled) return End("execution", "cancelled");
        if (!row.EnumerationCompleted || row.NativeOutcome != AgentRunOutcome.Completed ||
            row.ModelRequests.LastOrDefault()?.FinishReason == "length") return End("execution", "incomplete");
        if (overflow) return End("answer-limit", "unknown");
        var output = answer.ToString().Trim();
        if (request.History.Count == 0 && calls == 0 && HarnessJsonTasks.Recognize(input) is { } example)
        {
            var checks = new HarnessRubric("json", true, []).Grade(example.Reference, output, row.Id);
            return End("json-reference", checks.All(c => c.Passed) ? "verified" : "mismatch");
        }
        HarnessDailyFeedback Compare(string check, string expected) =>
            End(check, output == expected ? "verified" : "mismatch");
        var run = RunCommandRegex.Match(input);
        if (run.Success)
            return calls == 1 && command == run.Groups[1].Value.Trim() && exitCode.HasValue
                ? Compare("command-exit", exitCode.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))
                : End("command-exit", "unknown");
        var write = WriteReadbackRegex.Match(input);
        if (write.Success)
        {
            if (!writeConfirmed || !readAfterWrite || calls != 2 || failures > 0 || writePath != write.Groups[2].Value ||
                contents == null || readPath != writePath) return End("write-readback", "unknown");
            return End("write-readback", written == write.Groups[1].Value && contents == written ? "verified" : "mismatch");
        }
        var file = FileEvidenceRegex.Match(input);
        if (file.Success)
        {
            if (contents == null || readPath != file.Groups[1].Value || calls - lookups != 1 || failures > 0)
                return End("file-evidence", "unknown");
            if (file.Groups[2].Success)
            {
                var line = contents.ReplaceLineEndings("\n").Split('\n').ElementAtOrDefault(int.Parse(file.Groups[2].Value)-1);
                return string.IsNullOrWhiteSpace(line) ? End("file-line", "unknown") : Compare("file-line", line.Trim());
            }
            try
            {
                using var doc = JsonDocument.Parse(contents, new JsonDocumentOptions { AllowDuplicateProperties = false });
                var value = doc.RootElement;
                foreach (var name in file.Groups[3].Value.Split('.'))
                {
                    if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out var next))
                        return End("file-field", "unknown");
                    value = next;
                }
                if (value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                {
                    var expected = value.ToString().Trim();
                    if (expected.Length != 0) return Compare("file-field", expected);
                }
            }
            catch (JsonException) { }
            return End("file-field", "unknown");
        }
        var exact = ExactLiteralRegex.Match(input);
        if (exact.Success) return Compare("literal", exact.Groups[1].Value.Trim());
        var shape = JsonShapeRegex.Match(input);
        if (shape.Success)
        {
            try
            {
                using var doc = JsonDocument.Parse(output, new JsonDocumentOptions { AllowDuplicateProperties = false });
                return End("json-shape", doc.RootElement.ValueKind ==
                    (shape.Groups[1].Value == "对象" ? JsonValueKind.Object : JsonValueKind.Array) ? "format-only" : "mismatch");
            }
            catch (JsonException) { return End("json-shape", "mismatch"); }
        }
        return End(calls > 0 ? "tool-execution" : "open", "unknown");
    }
}
