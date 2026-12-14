using System.Runtime.CompilerServices;
using System.Text.Json;
using Dougong.Agent;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    private const string ReadFirstProfile = "tools-read-first-v7";

    // Outside RecordingClient: both streams consume real request slots and usage.
    // Never source an invocation from prose or continue a partial tool argument.
    private sealed class ReadFirstClient(IChatClient inner, RepairState state, string log) : DelegatingChatClient(inner)
    {
        private bool recovered;
        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var input = messages.ToArray();
            var updates = new List<ChatResponseUpdate>();
            await foreach (var update in base.GetStreamingResponseAsync(input, options, cancellationToken))
                updates.Add(update);
            if (!recovered && state.ReadFirst && !state.SubmissionPhase && state.CheckedEdit is null
                && state.CurrentRequest + 1 < state.SubmitAtRequest && state.RepairClock?.Elapsed.TotalSeconds < state.SubmitAfterSeconds
                && !updates.Any(u => u.Contents.OfType<FunctionCallContent>().Any())
                && RecoverableText(Path.Combine(log, $"transport-{state.CurrentRequest:D2}.json")))
            {
                recovered = true;
                RecordingClient.Timeline(log,"discard-text-only",state.CurrentRequest.ToString());
                var correction = new ChatMessage(ChatRole.User, $"No action was received. Send the native {state.ActionName} call only.");
                await foreach (var next in base.GetStreamingResponseAsync([..input, correction], options, cancellationToken))
                    yield return next;
                yield break;
            }
            foreach (var update in updates) yield return update;
        }
    }

    private static bool RecoverableText(string path)
    {
        if (!File.Exists(path)) return false;
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var trace = doc.RootElement;
        var usage = trace.GetProperty("UsageSnapshots");
        return trace.GetProperty("HasTerminalSignal").GetBoolean()
            && trace.GetProperty("FirstToolMs").ValueKind == JsonValueKind.Null
            && trace.GetProperty("StopReason").GetString() is "stop_sequence" or "end_turn" or "max_tokens"
            && usage.GetArrayLength() >= 2 && usage[usage.GetArrayLength()-1].TryGetProperty("output_tokens",out _);
    }

    private static async Task CheckReadFirstAsync(string root, string dir, CancellationToken ct)
    {
        var replay = new List<object>();
        foreach (var batch in new[]{3,4,5,7})
        {
            var trials = Path.Combine(root,$"batch-{batch}","trials");
            var trace = Directory.GetFiles(trials,"transport-01.json",SearchOption.AllDirectories).Single(RecoverableText);
            var repair = Path.GetDirectoryName(trace)!;
            var text = string.Concat(File.ReadLines(Path.Combine(repair,"events.jsonl")).Select(line =>
            {
                using var item = JsonDocument.Parse(line);
                return item.RootElement.TryGetProperty("Text",out var value) ? value.GetString() : "";
            }));
            if (!text.StartsWith("Let me ",StringComparison.Ordinal) || !text.Contains("```"))
                throw new InvalidDataException("Historical prose shape changed");
            var sandbox = Path.Combine(dir,"replay-"+batch);
            Directory.CreateDirectory(sandbox);
            File.Copy(trace,Path.Combine(sandbox,"transport-01.json"));
            var probe = new RepairState(sandbox){ReadFirst=true,RepairClock=global::System.Diagnostics.Stopwatch.StartNew(),SubmitAtRequest=11};
            var capture = new WorkflowCaptureClient();
            using var testClient = new ReadFirstClient(new RecordingClient(capture,sandbox,n=>{probe.CurrentRequest=n;return "read";}),probe,sandbox);
            var forwarded=0;
            await foreach(var _ in testClient.GetStreamingResponseAsync([new(ChatRole.User,"task")],null,ct)) forwarded++;
            if (probe.CurrentRequest!=2 || forwarded!=1 || !capture.MessageCounts.SequenceEqual(new[]{2,3}))
                throw new InvalidDataException("Text-only recovery must be charged exactly once");
            replay.Add(new { batch, text.Length, FenceOffset=text.IndexOf("```",StringComparison.Ordinal) });
        }
        var state = new RepairState(dir){ReadFirst=true,Directed=true,TransactionalActions=true,FinalRequestOnly=true};
        var source = string.Join("\n",Enumerable.Range(1,121).Select(i=>"// "+i));
        var path = Path.Combine(dir,state.TargetFile);
        await File.WriteAllTextAsync(path,source,ct);
        var tools = new[]{"read_file","apply_edits","submit_source"}.Select(n=>FinalGate(new RepairTool(n,state),state)).ToArray();
        void Expect(string name)
        {
            var options = new ChatOptions().Attach(tools.Select(t=>t.Descriptor).ToArray());
            ConfigureFinalRequest(state,++state.CurrentRequest,options);
            if(options.ReadToolDeclarations().Single().Id!=name) throw new InvalidDataException(name);
        }
        async Task<JsonElement> Call(int index, object args) => (await tools[index].ExecuteAsync(
            new("probe",tools[index].Descriptor.Id,JsonSerializer.SerializeToElement(args)),ct)).Content;
        Expect("read_file");
        if (!(await Call(1,new{})).TryGetProperty("error",out var error) || error.GetString()!="wrong-action" ||
            !(await Call(0,new{path=state.TargetFile,start_line=121})).TryGetProperty("error",out _)) throw new InvalidDataException("Skipped read");
        await Call(0,new{path=state.TargetFile});
        Expect("read_file");
        await Call(0,new{path=state.TargetFile,start_line=121});
        if ((await Call(1,new{})).GetProperty("error").GetString()!="wrong-action") throw new InvalidDataException("Same-turn edit");
        Expect("apply_edits");
        if (state.ReadHash!=Program.Hash(source) || File.ReadAllText(path)!=source) throw new InvalidDataException("Snapshot drift");
        state.SubmissionPhase=true;
        Expect("submit_source");
        await SaveAsync(dir,"read-first-replay.json",replay,ct);
        Console.WriteLine("Read-first checks passed: four recorded prose prefixes, paged read, dispatch and handoff.");
    }
}
