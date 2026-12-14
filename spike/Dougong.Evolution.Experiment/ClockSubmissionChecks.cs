using System.Text.Json;
using Dougong.Agent;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    private static async Task<Check[]> CheckClockSubmissionAsync(string directory, CancellationToken ct)
    {
        Directory.CreateDirectory(directory);
        var state = new RepairState(directory)
        {
            FinalRequestOnly = true, RepairSeconds = 420, SubmitAfterSeconds = 180, SubmitAtRequest = 11,
        };
        var checks = new List<Check>();
        var descriptors = new[] { new FinalProbe("read_file").Descriptor, new FinalProbe("submit_source").Descriptor };
        foreach (var (call, due, expected) in new[] { (1, false, 2), (10, false, 2), (11, false, 1), (3, true, 1) })
        {
            state.CurrentRequest = call; state.SubmissionPhase = due;
            var options = new ChatOptions { MaxOutputTokens = 8192 }.Attach(descriptors);
            ConfigureFinalRequest(state, call, options);
            var declarations = options.ReadToolDeclarations();
            checks.Add(new($"clock-tool-declaration-{call}-{due}", declarations.Count == expected
                && (expected == 2 || declarations.Single().Id == "submit_source" && options.MaxOutputTokens == 256), "Only explicit submit tool and bounded output when either boundary is reached"));
            foreach (var name in new[] { "read_file", "submit_source" })
            {
                var probe = new FinalProbe(name);
                await FinalGate(probe, state).ExecuteAsync(new("test", name, JsonSerializer.SerializeToElement(new { })), ct);
                checks.Add(new($"clock-execution-{call}-{due}-{name}", probe.Calls == (expected == 2 || name == "submit_source" ? 1 : 0), "Execution matches advertised phase"));
            }
        }
        checks.Add(new("clock-does-not-invent-submission", state.Submission is null, "Tool reservation never creates a receipt or scores unfinished code"));
        // Exercise real recording path: options changed after context callback for both APIs.
        foreach (var streaming in new[] { false, true })
        {
            var log = Path.Combine(directory, streaming ? "streaming" : "nonstreaming"); Directory.CreateDirectory(log);
            var capture = new WorkflowCaptureClient();
            using var client = new RecordingClient(capture, log, _ => { state.SubmissionPhase = true; return "submit current hash"; },
                (call, options) => ConfigureFinalRequest(state, call, options));
            var options = new ChatOptions().Attach(descriptors);
            if (streaming) await foreach (var _ in client.GetStreamingResponseAsync([new(ChatRole.User, "task")], options, ct)) { }
            else await client.GetResponseAsync([new(ChatRole.User, "task")], options, ct);
            using var request = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(log, "request-01.json"), ct));
            checks.Add(new("clock-recorded-" + streaming, request.RootElement.GetProperty("Tools").GetArrayLength() == 1
                && request.RootElement.GetProperty("MaxOutputTokens").GetInt32() == 256, "Wire-bound record follows time-reserved submission phase"));
        }
        await SaveAsync(directory, "checks.json", checks, ct);
        return checks.ToArray();
    }
}
