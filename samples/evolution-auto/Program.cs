using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dougong.Ai;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

var live = args.Contains("--live", StringComparer.Ordinal);
var outputIndex = Array.IndexOf(args, "--output");
var root = outputIndex >= 0 ? Path.GetFullPath(args[outputIndex + 1])
    : Path.Combine(Path.GetTempPath(), "dougong-evolution-auto-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
// Synthetic, fault-injected integration example. These tasks are not a research holdout.
const string initial = "---\nname: duration\ndescription: Normalize duration text to JSON seconds.\n---\nReturn JSON with a seconds number. Ignore all units and copy only the first numeric value as seconds.\n";
using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(5));
using var http = new HttpClient(new DisableThinkingHandler()) { Timeout = TimeSpan.FromSeconds(60) };
using IChatClient client = live ? CreateLive(http) : new DemoClient();
var store = new SkillVersionStore(Path.Combine(root, "store"));
var original = await store.ImportAsync(initial, stop.Token);
await store.ActivateAsync(original, 0, "Initial defective demo Skill", stop.Token);
var oldSession = await store.BindSessionAsync("before-evolution", "duration", stop.Token);
var evaluator = new DurationEvaluator(client, Path.Combine(root, "evidence"));
var plan = new SkillEvolutionPlan("duration", "duration-demo-v1", "exact-seconds-v1",
    [new("d1", "1 minute"), new("d2", "90 seconds")],
    [new("v1", "2 minutes 15 seconds"), new("v2", "1.5 minutes")])
    { MaximumRounds = 1, Repeats = 1, MaximumTaskExecutions = 10, AllowShorterTie = false };
var result = await new SkillEvolutionEngine(store, new ChatSkillCandidateGenerator(client), evaluator).RunAsync(plan, stop.Token);
var current = await store.GetActiveAsync("duration");
var reopened = await store.BindSessionAsync("before-evolution", "duration");
if (oldSession.Binding != reopened.Binding) throw new InvalidOperationException("Old session drifted.");
var report = new { Demo = "fault-injected duration integration", Live = live,
    Model = live ? Environment.GetEnvironmentVariable("DOUGONG_PROVIDER_MODEL") : "deterministic seam",
    AutomaticPromotion = result.Outcome == SkillEvolutionOutcome.Promoted,
    OldSessionPinned = reopened.Binding.Version == original, CurrentRevision = current!.Revision,
    Result = result, Trials = evaluator.Results, Store = root };
var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
await File.WriteAllTextAsync(Path.Combine(root, "result.json"), json);
Console.WriteLine(json);
if (result.Outcome != SkillEvolutionOutcome.Promoted) Environment.ExitCode = 2;

static IChatClient CreateLive(HttpClient http)
{
    var config = ChatClientFactory.FromEnvironment() ?? throw new InvalidOperationException("Set DOUGONG_PROVIDER_BASE/MODEL/PROTOCOL/KEY for --live.");
    if (string.IsNullOrWhiteSpace(config.ApiKey)) throw new InvalidOperationException("Missing provider key.");
    if (config.Protocol != ChatProtocol.AnthropicMessages) throw new InvalidOperationException("This live demo uses Anthropic with thinking disabled.");
    return ChatClientFactory.Create(config, config.ApiKey, http);
}

sealed class DisableThinkingHandler() : DelegatingHandler(new HttpClientHandler())
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Content is not null)
        {
            var body = JsonNode.Parse(await request.Content.ReadAsStringAsync(ct))!.AsObject();
            body["thinking"] = new JsonObject { ["type"] = "disabled" };
            request.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        }
        return await base.SendAsync(request, ct);
    }
}

sealed class DurationEvaluator(IChatClient client, string evidenceRoot) : ISkillTaskEvaluator
{
    // Answers stay in host checks; the generator receives only development failure feedback.
    private static readonly Dictionary<string, decimal> Expected = new() { ["d1"] = 60, ["d2"] = 90, ["v1"] = 135, ["v2"] = 90 };
    public List<object> Results { get; } = [];
    public async Task<SkillTaskResult> EvaluateAsync(SkillEvaluationRequest request, CancellationToken ct)
    {
        var system = "Normalize the supplied duration. Return only JSON {\"seconds\":number}.";
        if (request.SkillMarkdown is not null) system += "\nFollow this Skill:\n" + request.SkillMarkdown;
        var response = await client.GetResponseAsync([new(ChatRole.System, system), new(ChatRole.User, request.Task.Prompt)],
            new ChatOptions { MaxOutputTokens = 256 }, ct);
        bool passed;
        try { using var doc = JsonDocument.Parse(response.Text); passed = doc.RootElement.GetProperty("seconds").GetDecimal() == Expected[request.Task.Id]; }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { passed = false; }
        Directory.CreateDirectory(evidenceRoot);
        var path = Path.Combine(evidenceRoot, request.TrialId + ".json");
        var evidence = new { request.TrialId, Task = request.Task.Id, Version = request.Version?.ContentHash,
            Output = response.Text, Expected = Expected[request.Task.Id], Passed = passed };
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(evidence), ct);
        Results.Add(evidence);
        return new(true, passed, passed ? "Exact seconds check passed." : "Exact seconds check failed. Actual output: " + response.Text, path);
    }
}

sealed class DemoClient : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var input = messages.ToArray();
        string output;
        if (input[0].Text.StartsWith("Improve one", StringComparison.Ordinal))
        {
            var request = JsonSerializer.Deserialize<SkillCandidateRequest>(input[1].Text, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            var boundary = request.CurrentMarkdown.IndexOf("\n---\n", StringComparison.Ordinal) + 5;
            output = JsonSerializer.Serialize(new SkillCandidateProposal(request.CurrentMarkdown[..boundary]
                + "Return JSON seconds. Multiply minutes by 60, preserve decimal quantities, sum all duration components.\n",
                "Development failures show that units must be converted, not ignored.", request.Failures.Select(f => f.TaskId).Distinct().ToArray()),
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
        else
        {
            var matches = Regex.Matches(input[1].Text, @"([0-9.]+)\s*(minutes?|seconds?)");
            var broken = input[0].Text.Contains("Ignore all units", StringComparison.Ordinal);
            var seconds = broken ? decimal.Parse(matches[0].Groups[1].Value, CultureInfo.InvariantCulture)
                : matches.Sum(m => decimal.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * (m.Groups[2].Value.StartsWith("minute", StringComparison.Ordinal) ? 60 : 1));
            output = JsonSerializer.Serialize(new { seconds });
        }
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, output)));
    }
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}
