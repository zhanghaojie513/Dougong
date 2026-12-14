using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dougong.Agent;
using Dougong.Ai;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    private sealed class ProposalCaptureHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request, ct);
    }
    private static async Task<Check[]> CheckProposalFunctionAsync(string dir, CancellationToken ct)
    {
        Directory.CreateDirectory(dir); JsonNode? sent = null;
        var payload = JsonSerializer.Serialize(new ParameterChoice(new(true, false, true, 4096, 240, false, true), "Controlled codec fixture"), CompactEvidenceJson);
        var sse = "data: {\"type\":\"message_start\",\"message\":{\"usage\":{\"input_tokens\":5,\"output_tokens\":0}}}\n\n"
            + "data: " + JsonSerializer.Serialize(new { type = "content_block_start", index = 0, content_block = new { type = "tool_use", id = "control", name = ProposalFunctionName, input = new { } } }) + "\n\n"
            + "data: " + JsonSerializer.Serialize(new { type = "content_block_delta", index = 0, delta = new { type = "input_json_delta", partial_json = payload } }) + "\n\n"
            + "data: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"tool_use\"},\"usage\":{\"output_tokens\":20}}\n\n";
        using var http = new HttpClient(new ForceProposalFunctionHandler(dir, new TransportTraceHandler(dir, new ProposalCaptureHandler(async (request, token) =>
        {
            sent = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token));
            var content = new StringContent(sse, Encoding.UTF8); content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }), "disabled")));
        using var client = ChatClientFactory.Create(new ChatProviderConfig { Name = "control", BaseUrl = "https://example.invalid", Model = "control", Protocol = ChatProtocol.AnthropicMessages }, http);
        var response = await client.GetResponseAsync([new(ChatRole.User, "controlled codec fixture")], new ChatOptions { MaxOutputTokens = 2048 }.Attach([ProposalFunction()]), ct);
        var calls = response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().ToArray();
        var checks = new List<Check> { new("proposal-function-real-wire-choice-and-sdk-decoder", sent?["tool_choice"]?["name"]?.GetValue<string>() == ProposalFunctionName
            && sent?["thinking"]?["type"]?.GetValue<string>() == "disabled" && calls.Length == 1 && calls[0].Name == ProposalFunctionName
            && ToolSchemaValidator.Validate(ProposalFunction().InputSchema, JsonSerializer.SerializeToElement(calls[0].Arguments)) is null,
            "Actual Anthropic decoder consumes one structured inert function; no tool dispatcher/executor is involved") };
        var invalid = JsonNode.Parse(payload)!.AsObject(); invalid.Remove("hypothesis");
        checks.Add(new("proposal-function-schema-rejects-missing-root-field", ToolSchemaValidator.Validate(ProposalFunction().InputSchema, JsonSerializer.SerializeToElement(invalid)) is not null,
            "Required hypothesis is structurally outside parameters, not recovered or guessed"));
        var scope = JsonSerializer.SerializeToElement(SourceScopes("class Outer { class Inner { static void Helper() {} } void Call() { int state = 1; } }"), CompactEvidenceJson);
        var rows = scope.GetProperty("declarations").EnumerateArray().ToArray();
        checks.Add(new("source-scope-map-locates-nested-helper-and-local-owner", rows.Single(r => r.GetProperty("name").GetString() == "Helper").GetProperty("ownerType").GetString() == "Outer.Inner"
            && rows.Single(r => r.GetProperty("name").GetString() == "state").GetProperty("ownerMethod").GetString() == "Call"
            && !scope.GetProperty("compilationGuarantee").GetBoolean(), "Actual syntax-tree owners/line positions without extra compilation or semantic pass claims"));
        return checks.ToArray();
    }
    internal static async Task<int> RunProposalCodecAsync(CancellationToken ct, bool proTeacher = false)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory); while (root is not null && !File.Exists(Path.Combine(root.FullName, "Dougong.slnx"))) root = root.Parent;
        if (root is null) throw new IOException("Repository missing");
        var parent = Path.Combine(root.FullName, "artifacts", "auto-harness-real", proTeacher ? "proposal-codec-pro-v16" : "proposal-codec-v15"); Directory.CreateDirectory(parent);
        var dir = Path.Combine(parent, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir);
        Console.WriteLine("PROPOSAL CODEC: " + dir);
        var controls = await CheckProposalFunctionAsync(Path.Combine(dir, "controls"), ct); await SaveAsync(dir, "controls.json", controls, ct);
        if (controls.Any(c => !c.Passed)) return 2;
        var prior = Path.Combine(root.FullName, "artifacts", "auto-harness-real", "batch-v14", "20261211-023709-run-4b111a9c");
        var requestPath = Path.Combine(prior, "optimizer", "round-1", "input.json");
        var request = JsonSerializer.Deserialize<HarnessOptimizationRequest>(await File.ReadAllTextAsync(requestPath, ct), Program.Json)!;
        using var plan = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(prior, "plan.json"), ct));
        var history = plan.RootElement.GetProperty("PriorDevelopmentMemory").Deserialize<HistoricalSearchEvidence[]>(Program.Json)!;
        var error = ChatClientFactory.TryResolve(null, out var providers, out _); if (error is not null || providers is null) throw new ArgumentException("Provider missing");
        var config = proTeacher ? providers.Selected with { Model = "mimo-v2.6-pro" } : providers.Selected;
        if (config.Model is not ("mimo-v2.6-flash" or "mimo-v2.6-pro") || config.Protocol != ChatProtocol.AnthropicMessages || config.ReasoningEffort is not null) throw new InvalidDataException("Frozen provider required");
        await using (var claim = new FileStream(Path.Combine(parent, "codec.claim.json"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        { await JsonSerializer.SerializeAsync(claim, new { Directory = dir, SourceRequestHash = ByteHash(await File.ReadAllBytesAsync(requestPath, ct)), QualityEvidence = false }, Program.Json, ct); await claim.FlushAsync(ct); claim.Flush(true); }
        var generation = Path.Combine(dir, "generation");
        var result = await new AdaptiveParameterOptimizer(config, generation, history).ProposeAsync(request, ct);
        await SaveAsync(dir, "result.json", new { Accepted = result.RejectionRule is null, Proposal = result, Tokens = RawReportedTokens(generation),
            ActualTaskExecutions = 0, QualityEvidence = false, ToolsExecuted = false, StableValidationConsumed = false }, ct);
        Console.WriteLine("PROPOSAL CODEC: accepted=" + (result.RejectionRule is null) + "; tokens=" + RawReportedTokens(generation));
        return result.RejectionRule is null ? 0 : 2;
    }
}
