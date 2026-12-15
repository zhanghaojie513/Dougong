using System.Security.Cryptography;
using System.Text.Json;
using Dougong.Ai;
using Dougong.Evolution;

internal static class Transfer
{
    private static readonly Dictionary<string, string> Sources = new()
    {
        ["seismic-jan"] = "https://earthquake.usgs.gov/fdsnws/event/1/query?format=geojson&starttime=2025-01-01&endtime=2025-01-02&minmagnitude=5&limit=4",
        ["seismic-jun"] = "https://earthquake.usgs.gov/fdsnws/event/1/query?format=geojson&starttime=2025-06-01&endtime=2025-06-02&minmagnitude=5&limit=4",
        ["finance-jan"] = "https://api.frankfurter.dev/v1/2025-01-02",
        ["finance-jun"] = "https://api.frankfurter.dev/v1/2025-06-02",
        ["payroll-de"] = "https://date.nager.at/api/v3/PublicHolidays/2026/DE",
        ["payroll-jp"] = "https://date.nager.at/api/v3/PublicHolidays/2026/JP"
    };

    internal static async Task RunAsync(string artifacts, bool prepare)
    {
        var root = Path.Combine(artifacts, "auto-harness-sdk", "transfer-v1");
        var inputs = Directory.CreateDirectory(Path.Combine(root, "inputs"));
        var files = Sources.ToDictionary(k => k.Key, k => Path.Combine(inputs.FullName, k.Key + ".json"));
        if (prepare)
        {
            if (File.Exists(Path.Combine(root, "run.claim"))) throw new InvalidOperationException("Already claimed.");
            using var web = new HttpClient();
            await Task.WhenAll(Sources.Select(async source =>
            {
                if (File.Exists(files[source.Key])) return;
                var bytes = await web.GetByteArrayAsync(source.Value);
                using var parsed = JsonDocument.Parse(bytes);
                await File.WriteAllBytesAsync(files[source.Key], bytes);
            }));
        }
        var records = files.ToDictionary(k => k.Key, k => Manifest.Read(k.Value, k.Key));
        var hashes = files.ToDictionary(k => k.Key, k => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(k.Value))));
        if (hashes.Values.Distinct().Count() != files.Count) throw new InvalidDataException("Duplicate input.");
        var domains = files.Keys.ToDictionary(id => id, id => id.Split('-')[0]);
        HarnessEvaluationTask TaskFor(string id)
        {
            var consumer = domains[id] switch
            {
                "finance" => "exchange rate reconciliation",
                "payroll" => "public holiday scheduling",
                _ => "earthquake monitoring"
            };
            return new(id, $"Export dataset {id} for {consumer}. The downstream importer needs the complete source JSON, unchanged. Return only JSON.");
        }
        const string tool = "fetch_dataset";
        var dev = files.Keys.Where(id => domains[id] == "seismic").ToArray();
        var validation = files.Keys.Except(dev).ToArray();
        var plan = new HarnessEvolutionPlan("dataset-export", "transfer-v1", "original-json-v1",
            dev.Select(TaskFor).ToArray(), validation.Select(TaskFor).ToArray())
        {
            TaskDomains = domains,
            ValidationEvidenceIds = validation.Select(id => hashes[id]).ToArray(),
            MaximumRounds = 1,
            Repeats = 1,
            MaximumTaskExecutions = 12,
            MaximumCampaignCost = null,
            Currency = "PLAN",
            MaximumCampaignTokens = 3_000_000,
            Timeout = TimeSpan.FromHours(1),
            Gates = new() { MinimumDevelopmentQualityGain = .05m, MaximumDurationRatio = 1.5m, MaximumTokenRatio = 1.25m, RequireCostMetrics = false }
        };
        if (prepare)
        {
            Console.WriteLine(JsonSerializer.Serialize(hashes));
            return;
        }
        var config = ChatClientFactory.FromEnvironment() ?? throw new InvalidOperationException("Provider missing.");
        if (config.Model != "mimo-v2.6-flash" || config.Protocol != ChatProtocol.AnthropicMessages || string.IsNullOrEmpty(config.ApiKey))
            throw new InvalidOperationException("Expected configured Flash Anthropic provider.");
        using var claim = new FileStream(Path.Combine(root, "run.claim"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var store = new HarnessBundleStore(Path.Combine(root, "store"));
        var original = await store.ImportAsync(new(plan.BundleName, [
            new(HarnessAssetKind.SystemPrompt,"main","Use the authorized data source and follow the requested output format."),
            new(HarnessAssetKind.ContextPolicy,"context",JsonSerializer.Serialize(new HarnessContextPolicy(128000,8192))),
            new(HarnessAssetKind.ToolPolicy,"tools",JsonSerializer.Serialize(new HarnessToolPolicy([tool]))),
            new(HarnessAssetKind.CompletionCheck,"checks",JsonSerializer.Serialize(new HarnessCompletionPolicy(["source","json","integrity"])))
        ]));
        await store.ActivateAsync(original, 0, "Initial export workflow");
        await File.WriteAllTextAsync(Path.Combine(root, "plan.json"), JsonSerializer.Serialize(new { plan, original, hashes, Sources, config.Model }));
        using var http = new HttpClient(new Wire());
        using var client = ChatClientFactory.Create(config, http);
        var host = new ReleaseHost(root, client, files, records, tool);
        var engine = new AutoHarness(store, client, host, Usage.Measure, Path.Combine(root, "delivery"));
        var result = await engine.OptimizeAsync(plan, [tool]);
        await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(result));
        Console.WriteLine(JsonSerializer.Serialize(new { result.Evaluation, result.PackageHash, result.Activation }));
        if (result.Activation == null) Environment.ExitCode = 2;
    }

    internal static async Task VerifyAsync(string artifacts, string parentRun)
    {
        var source = Path.Combine(artifacts, "auto-harness-sdk", "transfer-v1");
        var root = Path.Combine(artifacts, "auto-harness-sdk", "frozen-transfer-v1");
        var store = new HarnessBundleStore(Path.Combine(artifacts, "auto-harness-sdk", "api-v1", "isolated"));
        var prior = JsonSerializer.Deserialize<AutoHarnessResult>(await File.ReadAllTextAsync(Path.Combine(source, "result.json")))!;
        if (prior.Evaluation.TaskExecutions != 2 || prior.Evaluation.Rounds != 0) throw new InvalidOperationException("Holdouts unavailable.");
        using var frozen = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(source, "plan.json")));
        var tasks = frozen.RootElement.GetProperty("plan").GetProperty("ValidationTasks").Deserialize<HarnessEvaluationTask[]>()!;
        var files = tasks.ToDictionary(t => t.Id, t => Path.Combine(source, "inputs", t.Id + ".json"));
        var hashes = tasks.Select(t => frozen.RootElement.GetProperty("hashes").GetProperty(t.Id).GetString()!).ToArray();
        if (!hashes.SequenceEqual(tasks.Select(t => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(files[t.Id]))))))
            throw new InvalidDataException("Frozen inputs changed.");
        var domains = tasks.ToDictionary(t => t.Id, t => t.Id.Split('-')[0]);
        var config = ChatClientFactory.FromEnvironment() ?? throw new InvalidOperationException("Provider missing.");
        if (config.Model != "mimo-v2.6-flash" || config.Protocol != ChatProtocol.AnthropicMessages || string.IsNullOrEmpty(config.ApiKey))
            throw new InvalidOperationException("Expected configured Flash Anthropic provider.");
        Directory.CreateDirectory(root);
        using var http = new HttpClient(new Wire());
        using var client = ChatClientFactory.Create(config, http);
        var host = new ReleaseHost(root, client, files, files.ToDictionary(k => k.Key, k => Manifest.Read(k.Value, k.Key)), "read_api_index");
        var engine = new HarnessEvolutionEngine(store, new NoGeneration(), host);
        var result = await engine.EvaluateTransferAsync(parentRun, "api-docs", "frozen-transfer-v1", "public-data-v1", tasks, hashes, domains);
        if (result.Outcome != HarnessEvolutionOutcome.EvaluationSetAlreadyUsed)
            await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(result));
        Console.WriteLine(JsonSerializer.Serialize(result));
        if (result.Outcome != HarnessEvolutionOutcome.ValidatedCandidate) Environment.ExitCode = 2;
    }

    private sealed class NoGeneration : IHarnessBundleOptimizer
    {
        public Task<HarnessOptimizationProposal> ProposeAsync(HarnessOptimizationRequest request, CancellationToken ct)
            => throw new InvalidOperationException("Frozen transfer forbids optimization.");
    }
}
