using System.Security.Cryptography;
using System.Text.Json;
using Dougong.Ai;
using Dougong.Evolution;

// Trusted host inbox. Each event links a real pinned session and a snapshot approved for evaluation.
internal static class MonitorHost
{
    internal sealed record Event(string SessionId, string Id, bool Passed, string EvidenceId, string DatasetHash);

    internal static async Task RunAsync(string root, string bundleName, bool once, CancellationToken ct)
    {
        root = Path.GetFullPath(root);
        var store = new HarnessBundleStore(Path.Combine(root, "store"));
        var active = await store.GetActiveAsync(bundleName, ct) ?? throw new InvalidOperationException("Missing active bundle");
        var config = ChatClientFactory.FromEnvironment() ?? throw new InvalidOperationException("Configure the provider.");
        if (config.Protocol != ChatProtocol.AnthropicMessages || string.IsNullOrEmpty(config.ApiKey))
            throw new InvalidOperationException("Expected an Anthropic provider with credentials.");
        using var http = new HttpClient(new Wire());
        using var client = ChatClientFactory.Create(config, http);
        var inbox = Directory.CreateDirectory(Path.Combine(root, "health"));
        var datasets = Directory.CreateDirectory(Path.Combine(root, "datasets"));
        Directory.CreateDirectory(Path.Combine(root, "claimed"));
        var reserve = Directory.CreateDirectory(Path.Combine(root, "reserve"));
        var consumed = Directory.CreateDirectory(Path.Combine(root, "processed"));
        var files = new Dictionary<string, string>();
        var expected = new Dictionary<string, JsonElement>();
        const string tool = "fetch_dataset";
        var host = new ReleaseHost(root, client, files, expected, tool);
        var engine = new AutoHarness(store, client, host, Usage.Measure, Path.Combine(root, "deliveries"));
        static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
        string Register(string path)
        {
            var bytes = File.ReadAllBytes(path);
            var hash = Hash(bytes);
            if (bytes.Length > 32768 || Path.GetFileNameWithoutExtension(path) != hash)
                throw new InvalidDataException("Dataset must be a bounded SHA-256 addressed file.");
            expected[hash] = JsonSerializer.Deserialize<JsonElement>(bytes);
            files[hash] = path;
            return hash;
        }
        async Task<HarnessEvolutionPlan?> Plan(HarnessHealthWindow window, CancellationToken token)
        {
            files.Clear();
            expected.Clear();
            foreach (var sample in window.Samples)
            {
                var entry = await ReadEvent(Path.Combine(consumed.FullName, sample.Id + ".json"), token);
                if (entry.EvidenceId != sample.EvidenceId || entry.Passed != sample.Passed)
                    throw new InvalidDataException("Host observation drift.");
                if (Directory.EnumerateFiles(Path.Combine(root, "claimed"), entry.DatasetHash + ".json", SearchOption.AllDirectories).Any())
                    throw new InvalidDataException("Prior holdout is ineligible for development.");
                Register(Path.Combine(datasets.FullName, entry.DatasetHash + ".json"));
            }
            if (files.Count < 2) return null;
            var development = files.Keys.ToArray();
            var held = reserve.GetFiles("*.json").OrderBy(f => f.Name, StringComparer.Ordinal).Take(2).ToArray();
            if (held.Length < 2) return null;
            var ids = held.Select(f => Register(f.FullName)).ToArray();
            if (development.Intersect(ids).Any()) throw new InvalidDataException("Development overlap.");
            var set = Guid.NewGuid().ToString("N");
            var frozen = Directory.CreateDirectory(Path.Combine(root, "claimed", set));
            foreach (var id in ids)
            {
                var path = Path.Combine(frozen.FullName, id + ".json");
                File.Move(files[id], path);
                files[id] = path;
            }
            static HarnessEvaluationTask Export(string id) => new(id, $"Export the entire JSON dataset {id} unchanged for machine import. Return only JSON.");
            return new(bundleName, set, "export-health-v1", development.Select(Export).ToArray(), ids.Select(Export).ToArray())
            {
                Repeats = 1,
                MaximumRounds = 1,
                MaximumTaskExecutions = 24,
                MaximumCampaignTokens = 3_000_000,
                MaximumCampaignCost = null,
                Currency = "PLAN",
                Timeout = TimeSpan.FromHours(1),
                ValidationEvidenceIds = ids,
                Gates = new() { MinimumDevelopmentQualityGain = .05m, MaximumDurationRatio = 1.5m, MaximumTokenRatio = 1.25m, RequireCostMetrics = false }
            };
        }
        var worker = new ContinuousAutoHarness(store, engine, active.Version.Name, Plan, 10, 3, [tool]);
        static async Task<Event> ReadEvent(string path, CancellationToken token)
        {
            var row = JsonSerializer.Deserialize<Event>(await File.ReadAllBytesAsync(path, token))!;
            if (!Guid.TryParseExact(row.Id, "N", out _) || Path.GetFileNameWithoutExtension(path) != row.Id ||
                row.DatasetHash.Length != 64 || row.DatasetHash.Any(c => !char.IsAsciiHexDigitUpper(c)))
                throw new InvalidDataException("Invalid event identity.");
            return row;
        }
        using var lease = new FileStream(Path.Combine(root, "monitor.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        do
        {
            foreach (var file in inbox.GetFiles("*.json").OrderBy(f => f.LastWriteTimeUtc))
            {
                var row = await ReadEvent(file.FullName, ct);
                var binding = await store.FindBindingAsync(row.SessionId, bundleName, ct) ?? throw new InvalidDataException("Unbound session.");
                var path = Path.Combine(consumed.FullName, file.Name);
                if (!File.Exists(path)) File.Copy(file.FullName, path);
                if (row != await ReadEvent(path, ct)) throw new InvalidDataException("Changed duplicate event.");
                await worker.RecordAsync(new(row.Id, binding, row.Passed, row.EvidenceId), ct);
                file.Delete();
            }
            Console.WriteLine(JsonSerializer.Serialize(await worker.AdvanceAsync(ct)));
            if (!once) await Task.Delay(TimeSpan.FromSeconds(30), ct);
        } while (!once);
    }
}
