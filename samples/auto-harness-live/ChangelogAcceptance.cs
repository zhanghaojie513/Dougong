using Dougong.Evolution;
using Dougong.Ai;
using System.Text.Json;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.AI;
using System.Runtime.CompilerServices;

internal static class ChangelogAcceptance
{
    // Exercise degradation on a separate copy after normal activation. Never used for candidate evaluation.
    private sealed class TruncationFault(IChatClient inner) : DelegatingChatClient(inner)
    {
        internal bool Enabled;
        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {

            await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
            {
                if (Enabled && update.FinishReason != null) update.FinishReason = ChatFinishReason.Length;
                yield return update;
            }
        }
    }

    private const string Goal = "Semantic JSON object for release notes, required array fields Added, Fixed, Changed. " +
        "Use only conventional commit prefix before scope or colon: feat maps to Added, fix to Fixed, everything else to Changed, " +
        "including release, merge, docs and test even when subject mentions a fix. Use bare seven-character commit IDs, " +
        "retain input order within each group and include empty groups. Ignore whitespace and object key order.";
    internal static async Task Run(string repo, string root, string phase)
    {
        var config = ChatClientFactory.FromEnvironment() ?? throw new InvalidOperationException("Configure provider.");
        if (config.Protocol != ChatProtocol.AnthropicMessages) throw new InvalidOperationException("Expected Anthropic Messages.");
        using var http = new HttpClient(new Wire());
        using var client = ChatClientFactory.Create(config, http);
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, "history.txt");
        var early = phase == "changelog-earlier" || File.Exists(Path.Combine(root, "earlier"));
        if (phase is "changelog" or "changelog-earlier")
        {
            using var claim = new FileStream(Path.Combine(root, "claim"), FileMode.CreateNew);
            if (early) File.WriteAllText(Path.Combine(root, "earlier"), "separate development and holdout set");
            var info = new ProcessStartInfo("git", early ? "log --skip=264 -60 --format=%H%x09%s HEAD" : "log -264 --format=%H%x09%s HEAD") { WorkingDirectory = repo, RedirectStandardOutput = true };
            using var git = Process.Start(info)!;
            var history = await git.StandardOutput.ReadToEndAsync();
            await git.WaitForExitAsync();
            if (git.ExitCode != 0) throw new InvalidDataException();
            File.WriteAllText(file, history);
        }
        var rows = File.ReadAllLines(file);
        if (rows.Length != (early ? 60 : 264) || rows.Select(line => line[..7]).Distinct().Count() != rows.Length) throw new InvalidDataException();
        static HarnessExample Example(string[] records)
        {
            var groups = new Dictionary<string, List<string>> { { "Added", [] }, { "Fixed", [] }, { "Changed", [] } };
            foreach (var line in records)
            {
                var type = line[41..].Split('(', ':')[0];
                groups[type switch { "feat" => "Added", "fix" => "Fixed", _ => "Changed" }].Add(line[..7]);
            }
            var prompt = "请按项目的 Keep a Changelog 约定将以下 Git 提交归入 Added、Fixed、Changed 三组。返回 JSON 对象，每组仅列短提交号，按原顺序，不遗漏，不附说明。\n" + string.Join('\n', records);
            return new(records[0][..40], prompt, JsonSerializer.Serialize(groups));
        }
        var tasks = rows.Chunk(early ? 5 : 12).Select(Example).ToArray();
        var baseline = new HarnessBundle("changelog", [
            new(HarnessAssetKind.SystemPrompt,"main","You are a release engineering assistant. Follow the user's format and conventional commit types."),
            new(HarnessAssetKind.ContextPolicy,"context",JsonSerializer.Serialize(new HarnessContextPolicy(128000,8192))),
            new(HarnessAssetKind.ToolPolicy,"tools",JsonSerializer.Serialize(new HarnessToolPolicy([]))),
            new(HarnessAssetKind.CompletionCheck,"checks",JsonSerializer.Serialize(new HarnessCompletionPolicy(["json","reference"])))]);
        var opts = new HarnessServiceOptions(root, config.Model + "-anthropic-no-thinking-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(config.BaseUrl + config.MessagesPath))), Goal, baseline,
            new("""{"Added":[],"Fixed":[],"Changed":["abc1234"]}""", ["""{ "Changed":["abc1234"],"Fixed":[],"Added":[] }"""], ["{}", """{"Added":[],"Fixed":["abc1234"],"Changed":[]}"""]));
        var drill = phase == "changelog-drill";
        var simulated = new TruncationFault(client);
        var service = await HarnessService.OpenAsync(opts, drill ? simulated : client, Usage.Measure, _ => [], new Approve());
        if (phase is "changelog" or "changelog-earlier")
        {
            foreach (var item in tasks.Take(2)) await service.ReserveAsync(item);
            for (int i = 2; i < 12; i++)
            {
                var reply = await service.ServeAsync("live-" + i, tasks[i]);
                Console.WriteLine($"{i} passed={reply.Evaluation.Passed} {reply.Evaluation.Feedback.Split(" Goal:")[0]}");
                if (!reply.Recorded || !reply.Evaluation.Completed) throw new InvalidDataException("Incomplete case.");
            }
        }
        if (drill)
        {
            if (!File.Exists(Path.Combine(root, "drill-only")) || (await service.ActiveAsync())?.Revision != 2) throw new InvalidOperationException();
            if (early)
            {
                var health = File.ReadAllLines(Path.Combine(root, "health-inputs.txt"));
                if (health.Length != 50 || health.Intersect(rows).Any()) throw new InvalidDataException();
                tasks = [.. tasks, .. health.Chunk(5).Select(Example)];
            }
            for (int i = 12; i < 22; i++)
            {
                simulated.Enabled = i >= 19;
                var reply = await service.ServeAsync("live-" + i, tasks[i]);
                if (!reply.Recorded || reply.Evaluation.Completed == simulated.Enabled) throw new InvalidDataException();
                Console.WriteLine($"{i} passed={reply.Evaluation.Passed} injected={simulated.Enabled}");
            }
        }
        var cycle = await service.AdvanceAsync();
        Console.WriteLine(JsonSerializer.Serialize(cycle));
        if (drill && cycle.Stage != "RolledBack") throw new InvalidDataException();
    }
}
