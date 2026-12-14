using System.Security.Cryptography;
using System.Text;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

namespace Dougong.Cli;

internal static class LiveHarnessCaptureHost
{
    internal static HarnessLiveCapture? Create(string workspace, int contextWindow, int outputReserve)
    {
        if (Environment.GetEnvironmentVariable("DOUGONG_HARNESS_CAPTURE") is "0" or "false") return null;
        var root = Environment.GetEnvironmentVariable("DOUGONG_HARNESS_CAPTURE_DIRECTORY");
        if (string.IsNullOrWhiteSpace(root)) root = Path.Combine(Path.GetFullPath(workspace), ".dougong", "harness-live");
        var configuration = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            "cli-passive-v2|" + Path.GetFullPath(workspace) + "|" + contextWindow + "|" + outputReserve)));
        return new(new FileHarnessLiveObservationSink(root), configuration, TimeSpan.FromSeconds(30), Log.Warning);
    }
    internal static IChatClient ApplyExplicitOutput(IChatClient client, int maximum) => new ExplicitOutputClient(client, maximum);
    private sealed class ExplicitOutputClient(IChatClient inner, int maximum) : IChatClient
    {
        private ChatOptions Options(ChatOptions? options)
        { var copy = options?.Clone() ?? new(); copy.MaxOutputTokens ??= maximum; return copy; }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => inner.GetResponseAsync(messages, Options(options), cancellationToken);
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => inner.GetStreamingResponseAsync(messages, Options(options), cancellationToken);
        public object? GetService(Type type, object? key = null) => inner.GetService(type, key);
        public void Dispose() { }
    }
}
