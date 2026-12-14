using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dougong.Agent;

/// <summary>Builds a reviewable draft from committed session evidence; does not infer completion criteria or success.</summary>
public static class TaskHandoffDraftBuilder
{
    public static async Task<TaskHandoffContent> FromSessionFileAsync(string sessionId, string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), Encoding.UTF8);
        var first = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        SessionRecordReader.ValidateHeader(first, path, out _);
        string goal = "", progress = "尚无助手结论，请填写当前进度。";
        var sources = new List<DecisionMemorySource>();
        var checks = new List<HandoffCheck>();
        var pending = new Dictionary<string, (string Command, long Sequence)>(StringComparer.Ordinal);
        var line = first;
        while (line is not null)
        {
            var kind = SessionRecordReader.Read(line, out var record);
            if (kind is SessionLineKind.Stop or SessionLineKind.End) break;
            if (kind == SessionLineKind.Record)
            {
                var payload = record!.Payload;
                if (record.Kind == nameof(StoreRecordKind.UserInput))
                {
                    goal = payload.ValueKind == JsonValueKind.String ? payload.GetString() ?? ""
                        : payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("text", out var input) ? input.GetString() ?? "" : "";
                    if (goal.Length > 4000) goal = goal[..4000];
                    sources.RemoveAll(s => s.Reference.StartsWith("user:", StringComparison.Ordinal));
                    sources.Add(new DecisionMemorySource($"user:session:{sessionId}@{record.Sequence}", goal));
                }
                else if (record.Kind == nameof(StoreRecordKind.ModelResponse))
                {
                    var text = payload.ValueKind == JsonValueKind.String ? payload.GetString()
                        : payload.TryGetProperty("text", out var t) ? t.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        progress = text.Length > 6000 ? text[^6000..] : text;
                        sources.RemoveAll(s => s.Reference.StartsWith("assistant:", StringComparison.Ordinal));
                        sources.Add(new DecisionMemorySource($"assistant:session:{sessionId}@{record.Sequence}", progress));
                    }
                }
                else if (record.Kind == nameof(StoreRecordKind.ToolCallStarted)
                    && payload.TryGetProperty("tool", out var tool) && tool.GetString()?.Contains("shell", StringComparison.OrdinalIgnoreCase) == true)
                {
                    var arguments = payload.GetProperty("arguments");
                    using var args = JsonDocument.Parse(arguments.ValueKind == JsonValueKind.String ? arguments.GetString()! : arguments.GetRawText());
                    if (args.RootElement.TryGetProperty("command", out var cmd) && cmd.GetString() is { Length: > 0 and <= 2000 } command
                        && Regex.IsMatch(command, @"\b(dotnet\s+(build|test)|(?:npm|pnpm|yarn)\s+(test|run\s+(test|lint|build))|bash\s+[^\r\n]*checks)\b"))
                        pending[payload.GetProperty("id").GetString()!] = (command, record.Sequence);
                }
                else if (record.Kind == nameof(StoreRecordKind.ToolCallCompleted)
                    && payload.TryGetProperty("id", out var id) && id.GetString() is { } key && pending.Remove(key, out var start))
                {
                    var status = HandoffCheckStatus.Unknown;
                    var evidence = payload.GetRawText();
                    if (payload.TryGetProperty("content", out var result) && result.ValueKind == JsonValueKind.String)
                    {
                        using var content = JsonDocument.Parse(result.GetString()!);
                        if (payload.TryGetProperty("outcome", out var outcome) && outcome.GetString() == "Succeeded"
                            && content.RootElement.TryGetProperty("exitCode", out var exit) && exit.TryGetInt32(out var exitCode))
                            status = exitCode == 0 ? HandoffCheckStatus.Passed : HandoffCheckStatus.Failed;
                    }
                    if (checks.Count == 30) checks.RemoveAt(0);
                    checks.Add(new HandoffCheck(start.Command, status, new DecisionMemorySource(
                        $"session:{sessionId}@{record.Sequence}", evidence.Length > 1500 ? evidence[..1500] : evidence)));
                }
            }
            line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        }
        if (string.IsNullOrWhiteSpace(goal)) throw new InvalidOperationException("原会话没有可交接的用户输入。");
        foreach (var start in pending.Values)
            checks.Add(new HandoffCheck(start.Command, HandoffCheckStatus.Unknown,
                new DecisionMemorySource($"session:{sessionId}@{start.Sequence}", "存在执行开始记录，未找到终态，结果待核实。")));
        return new TaskHandoffContent(sessionId, goal, [], progress, checks.TakeLast(30).ToArray(), [], [], "", [], sources, []);
    }
}
