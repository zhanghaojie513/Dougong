using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private static async Task<Check[]> CheckWorkflowAsync(string directory, CancellationToken ct)
    {
        Directory.CreateDirectory(directory);
        var edited = false;
        var currentHash = "original";
        string? passHash = null;
        var messages = new List<ChatMessage> { new(ChatRole.User, "public task only") };
        var capture = new WorkflowCaptureClient();
        using var recording = new RecordingClient(capture, directory, call => WorkflowHint(call, edited, currentHash == passHash, passHash is null ? 0 : 1));
        await recording.GetResponseAsync(messages, cancellationToken: ct);
        edited = true;
        currentHash = "edited";
        passHash = currentHash;
        await foreach (var _ in recording.GetStreamingResponseAsync(messages, cancellationToken: ct)) { }
        currentHash = "edited-again";
        await recording.GetResponseAsync(messages, cancellationToken: ct);
        var requests = Enumerable.Range(1, 3).Select(i => JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, $"request-{i:D2}.json")))).ToArray();
        try
        {
            var recorded = requests.Select(d => d.RootElement.GetProperty("Messages")[1].GetProperty("Text").GetString()).ToArray();
            return [
                new("workflow-records-actual-prompt", recorded.SequenceEqual(capture.Reminders), "streaming and nonstreaming requests record exactly the reminder sent"),
                new("workflow-no-history-accumulation", messages.Count == 1 && capture.MessageCounts.All(c => c == 2), "one transient reminder per call; original history untouched"),
                new("workflow-progress-and-pass-version", recorded[0]!.Contains("Request 1/12") && recorded[0]!.Contains("version: False") && recorded[1]!.Contains("verification: True") && recorded[2]!.Contains("verification: False") && recorded[2]!.Contains("Request 3/12"), "pass follows current hash and counter includes stream calls"),
                new("workflow-final-request-budget", WorkflowHint(12, true, false, 2).Contains("0 further requests remain"), "remaining calls cannot go negative"),
            ];
        }
        finally { foreach (var request in requests) request.Dispose(); }
    }

    private sealed class WorkflowCaptureClient : IChatClient
    {
        internal List<string?> Reminders { get; } = [];
        internal List<int> MessageCounts { get; } = [];
        private void Capture(IEnumerable<ChatMessage> messages)
        {
            var snapshot = messages.ToArray();
            MessageCounts.Add(snapshot.Length);
            Reminders.Add(snapshot[^1].Text);
        }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Capture(messages);
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "done")));
        }
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Capture(messages);
            await Task.CompletedTask;
            yield return new ChatResponseUpdate(ChatRole.Assistant, "done");
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
