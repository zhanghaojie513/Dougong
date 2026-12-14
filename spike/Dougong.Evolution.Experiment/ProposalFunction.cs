using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dougong.Agent;

namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    private const string ProposalFunctionName = "propose_harness_configuration";
    private static ToolDescriptor ProposalFunction()
    {
        object Boolean() => new { type = "boolean" };
        var parameters = new Dictionary<string, object>
        {
            ["compileEdits"] = new { type = "boolean", @enum = new[] { true } }, ["earlyPublicFeedback"] = Boolean(), ["diagnosticContext"] = new { type = "boolean", @enum = new[] { true } },
            ["maximumOutputTokens"] = new { type = "integer", @enum = new[] { 2048, 4096, 6144, 8192 } },
            ["submitAfterSeconds"] = new { type = "integer", @enum = new[] {180,240,300} }, ["contractReview"] = Boolean(),
            ["preloadSource"] = new { type = "boolean", @enum = new[] { true } }, ["contractEvidence"] = Boolean(), ["methodDelta"] = new { type = "string", maxLength = 1800 },
        };
        return new(ProposalFunctionName, ProposalFunctionName, "1", "Return one inert declarative harness configuration. This declaration has NO executor, filesystem, network or activation action; the host validates and evaluates data separately.",
            JsonSerializer.SerializeToElement(new { type = "object", properties = new { parameters = new { type = "object", properties = parameters, required = parameters.Keys.ToArray(), additionalProperties = false },
                hypothesis = new { type = "string", minLength = 1, maxLength = 4096 } }, required = new[] { "parameters", "hypothesis" }, additionalProperties = false }));
    }
    private sealed class ForceProposalFunctionHandler(string directory, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var original = request.Content ?? throw new InvalidDataException("Missing proposal request");
            var body = JsonNode.Parse(await original.ReadAsStringAsync(ct))!.AsObject();
            if (body["tools"] is not JsonArray tools || tools.Count != 1 || tools[0]?["name"]?.GetValue<string>() != ProposalFunctionName)
                throw new InvalidDataException("Proposal client allows one inert function only");
            body["tool_choice"] = new JsonObject { ["type"] = "tool", ["name"] = ProposalFunctionName };
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"); original.Dispose();
            await SaveAsync(directory, "proposal-interface.json", new { Mode = "forced-declarative-function.v1", Tool = ProposalFunctionName, RequestedModel = body["model"]?.GetValue<string>(), ExecutorRegistered = false,
                SchemaHash = Program.Hash(ProposalFunction().InputSchema.GetRawText()), AdditionalHttpCalls = 0 }, ct);
            return await base.SendAsync(request, ct);
        }
    }
}
