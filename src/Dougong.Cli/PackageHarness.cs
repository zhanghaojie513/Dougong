using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dougong.Agent;
using Dougong.Ai;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

namespace Dougong.Cli;

// One explicit deployment per directory. Never attach a lossless-output policy to general chat.
internal sealed class PackageHarness(string root, IChatClient client) : IHarnessBundleEvaluator
{
    private const string Name = "package-inventory";
    private const string Tool = "inspect_package";
    private readonly HarnessBundleStore store = new(Path.Combine(root, "store"));
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private string PathFor(string kind, string id) => Path.Combine(root, kind, id);
    private static string NewId() => Guid.NewGuid().ToString("N");

    internal static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h")
        {
            AutoHarnessCli.PrintHelp();
            return 0;
        }
        if (AutoHarnessCli.Handles(args[0]))
        {
            using var cliStop = new CancellationTokenSource();
            void OnCancel(object? sender, ConsoleCancelEventArgs e) { e.Cancel = true; cliStop.Cancel(); }
            Console.CancelKeyPress += OnCancel;
            try { return await AutoHarnessCli.RunAsync(args, cliStop.Token).ConfigureAwait(false); }
            finally { Console.CancelKeyPress -= OnCancel; }
        }
        if (args is not (["export" or "reserve", _, _] or ["watch" or "once" or "verify", _] or ["verify" or "backup", _, _] or ["restore", _, _, _]))
        {
            AutoHarnessCli.PrintHelp();
            return 2;
        }
        using var stop = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs e) { e.Cancel = true; stop.Cancel(); }
        Console.CancelKeyPress += Cancel;
        try
        {
            var dir = Path.GetFullPath(args[1]);
            if (args[0] == "verify") return HarnessArchive.Verify(dir, args.ElementAtOrDefault(2));
            if (args[0] == "backup") return HarnessArchive.Backup(dir, Path.GetFullPath(args[2]));
            if (args[0] == "restore") return await HarnessArchive.Restore(dir, Path.GetFullPath(args[2]), args[3], stop.Token);
            Directory.CreateDirectory(dir);
            if (args[0] == "reserve")
            {
                Terminal.Output.Line(Register(dir, args[2], true));
                return 0;
            }
            if (ChatClientFactory.TryResolve(null, out var catalog, out _) != null ||
                catalog?.Selected is not { Protocol: ChatProtocol.AnthropicMessages } config)
                throw new InvalidOperationException("Configure an Anthropic Messages provider.");
            using var http = OutboundHttp.CreateWithHandler(new Wire(), Log.Warning);
            using var chat = ChatClientFactory.Create(config, http);
            var host = new PackageHarness(dir, chat);
            host.PinProvider(config);
            await host.Initialize(stop.Token);
            if (args[0] == "export") return await host.Export(Register(dir, args[2], false), stop.Token);
            await host.Monitor(args[0] == "once", stop.Token);
            return 0;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 130; }
        catch (Exception ex)
        {
            var detail = ex switch
            {
                FileNotFoundException => "Required input or archive object missing.",
                InvalidDataException => "Invalid package, inconsistent evidence, or deployment settings changed.",
                HttpRequestException http => $"Provider request failed ({http.StatusCode}).",
                IOException => "Check file access, free space and the single monitor lease.",
                _ => "Check provider configuration and deployment directory."
            };
            Console.Error.WriteLine($"harness: {ex.GetType().Name} ({ex.HResult}) {detail}");
            return 1;
        }
        finally { Console.CancelKeyPress -= Cancel; }
    }

    private void PinProvider(ChatProviderConfig config)
    {
        var fingerprint = Hash(Encoding.UTF8.GetBytes(config.BaseUrl + "|" + config.MessagesPath));
        Put(Path.Combine(root, "provider.json"), JsonSerializer.SerializeToUtf8Bytes(new
        { config.Model, config.Protocol, fingerprint, thinking = "disabled", maxRequests = 12, maxOutput = 8192, seconds = 420 }));
    }

    // Atomic write-once. A repeated request may never replace prior evidence.
    internal static void Put(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + NewId() + ".tmp";
        try
        {
            File.WriteAllBytes(temp, data);
            try { File.Move(temp, path); }
            catch (IOException) when (File.Exists(path))
            {
                if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(data))
                    throw new InvalidDataException("Conflicting immutable record.");
            }
        }
        finally { File.Delete(temp); }
    }

    private static string Register(string dir, string file, bool reserve)
    {
        using var stream = File.OpenRead(file);
        if (!file.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) || stream.Length > 32 * 1024 * 1024)
            throw new InvalidDataException("Expected a package up to 32 MiB.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var bytes = buffer.ToArray();
        var id = Hash(bytes);
        _ = Manifest(bytes);
        Put(Path.Combine(dir, "inputs", id + ".nupkg"), bytes);
        Put(Path.Combine(dir, "roles", id), Encoding.UTF8.GetBytes(reserve ? "reserve" : "serving"));
        return id;
    }

    private static JsonElement Manifest(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes));
        if (zip.Entries.Count is < 1 or > 128 || zip.Entries.Sum(e => e.Length) > 64 * 1024 * 1024)
            throw new InvalidDataException("Oversized inventory.");
        var entries = zip.Entries.OrderBy(e => e.FullName, StringComparer.Ordinal).Select(e =>
        {
            using var content = e.Open();
            return new { path = e.FullName, bytes = e.Length, sha256 = Convert.ToHexString(SHA256.HashData(content)) };
        }).ToArray();
        var result = JsonSerializer.SerializeToElement(new { sha512 = Convert.ToBase64String(SHA512.HashData(bytes)), entries });
        if (result.GetRawText().Length > 32768) throw new InvalidDataException("Inventory too large.");
        return result;
    }

    private async Task Initialize(CancellationToken ct)
    {
        if (await store.GetActiveAsync(Name, ct) != null) return;
        var baseline = await store.ImportAsync(new(Name, [
            new(HarnessAssetKind.SystemPrompt,"main","Use local tools for export data. Fulfill the requested export format precisely."),
            new(HarnessAssetKind.ContextPolicy,"context",JsonSerializer.Serialize(new HarnessContextPolicy(128000,8192))),
            new(HarnessAssetKind.ToolPolicy,"tools",JsonSerializer.Serialize(new HarnessToolPolicy([Tool]))),
            new(HarnessAssetKind.CompletionCheck,"checks",JsonSerializer.Serialize(new HarnessCompletionPolicy(["source","json","integrity"])))
        ]), ct);
        try { await store.ActivateAsync(baseline, 0, "Package inventory", ct); }
        catch (InvalidOperationException) { if (await store.GetActiveAsync(Name, ct) == null) throw; }
    }

    private static HarnessEvaluationTask TaskFor(string id) =>
        new(id, $"Export the complete inventory for package {id} for release verification. Return the tool JSON unchanged, including all hashes and entries, with no markdown.");

    private sealed record Observation(string Id, string Input, HarnessBundleBinding Binding, HarnessTaskEvaluation Score);
    private async Task<int> Export(string input, CancellationToken ct)
    {
        var id = NewId();
        var session = await store.BindSessionAsync(id, Name, ct);
        HarnessTaskEvaluation score;
        string output;
        try { (score, output) = await Execute(session, TaskFor(input), ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is TimeoutException or OperationCanceledException or HttpRequestException)
        {
            // Service failures affect health. They are never counted as successful, metered evaluation trials.
            score = new(false, false, [new("availability", false, id)], null, ex.GetType().Name, id);
            output = "";
            Put(PathFor("reports", id + ".json"), JsonSerializer.SerializeToUtf8Bytes(new
            { task = TaskFor(input), session.Binding, score, time = DateTimeOffset.UtcNow }));
        }
        var row = new Observation(id, input, session.Binding, score);
        Put(PathFor("events", id + ".json"), JsonSerializer.SerializeToUtf8Bytes(row));
        Console.Error.WriteLine(JsonSerializer.Serialize(new { id, input, session.Binding.ActivationRevision, score.Passed, score.Completed }));
        if (!score.Completed || !score.Passed) return 3;
        Terminal.Output.Line(output);
        return 0;
    }

    public async Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest request, CancellationToken ct)
    {
        var trial = new HarnessBundleStore(PathFor("trials", request.TrialId));
        if (await trial.ImportAsync(request.Bundle, ct) != request.Version) throw new InvalidDataException();
        await trial.ActivateAsync(request.Version, 0, "Independent trial", ct);
        var session = await trial.BindSessionAsync(request.TrialId, Name, ct);
        return (await Execute(session, request.Task, ct)).Score;
    }

    private async Task<(HarnessTaskEvaluation Score, string Output)> Execute(PinnedHarnessSession session, HarnessEvaluationTask task, CancellationToken ct)
    {
        var id = session.Binding.SessionId;
        var bytes = await File.ReadAllBytesAsync(PathFor("inputs", task.Id + ".nupkg"), ct);
        if (Hash(bytes) != task.Id) throw new InvalidDataException("Input drift.");
        var expected = Manifest(bytes);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(420));
        var meter = new Usage(client);
        var watch = Stopwatch.StartNew();
        var run = await session.RunWorkflowAsync(new(id, "inventory", [], task.Prompt, 12), meter,
            [new Inventory(expected)], new Approve(), authorizeOutput: r => r.ToolId == Tool, ct: deadline.Token);
        watch.Stop();
        var trace = run.Trace;
        var source = trace.Calls is [{ ToolId: Tool, Outcome: ToolCallOutcome.Succeeded } call] &&
            call.ContentHash == Hash(Encoding.UTF8.GetBytes(expected.GetRawText()));
        bool json = false, integrity = false;
        try
        {
            using var parsed = JsonDocument.Parse(run.Output);
            json = parsed.RootElement.ValueKind == JsonValueKind.Object;
            integrity = JsonElement.DeepEquals(parsed.RootElement, expected);
        }
        catch (JsonException) { }
        HarnessCheckResult[] checks = [new("source", source, id), new("json", json, id), new("integrity", integrity, id)];
        var complete = trace.Outcome == AgentRunOutcome.Completed && meter.Bills.Count == trace.Requests && trace.Requests > 0;
        var passed = complete && session.AcceptCompletion(trace.Outcome, checks);
        var score = new HarnessTaskEvaluation(complete, passed, checks,
            new(passed ? 1 : 0, (decimal)watch.Elapsed.TotalSeconds, new(complete ? meter.Bills.Sum() : null, null, "PLAN")),
            string.Join(", ", checks.Where(c => !c.Passed).Select(c => c.Name + " failed")), id)
        { ExecutionEvidence = JsonSerializer.SerializeToElement(new { trace }) };
        Put(PathFor("reports", id + ".json"), JsonSerializer.SerializeToUtf8Bytes(new
        { task, session.Binding, run, meter.Bills, score, time = DateTimeOffset.UtcNow }));
        return (score, run.Output);
    }

    private sealed class Inventory(JsonElement value) : IAgentTool
    {
        public ToolDescriptor Descriptor { get; } = new(Tool, Tool, "1", "Read the complete JSON manifest of the selected package.",
            JsonSerializer.SerializeToElement(new { type = "object", properties = new { }, additionalProperties = false }));
        public ToolExecutionPlan DescribeExecution(JsonElement args) => ToolExecutionPlan.Serial;
        public ToolPermission DescribePermission(JsonElement args) => new(ToolAccess.Read, true, [], [], []);
        public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken ct) =>
            ValueTask.FromResult(new AgentToolResult(value));
    }
    private sealed class Approve : IToolApprover
    {
        public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest r, CancellationToken ct = default)
            => ValueTask.FromResult(ToolApprovalDecision.Allow("Only local inventory is registered"));
    }
    private sealed class Wire : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
            body["thinking"] = new JsonObject { ["type"] = "disabled" };
            request.Content.Dispose();
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            return await base.SendAsync(request, ct);
        }
    }
    private sealed class Usage(IChatClient client) : DelegatingChatClient(client)
    {
        internal List<long> Bills { get; } = [];
        private int requests;
        internal static HarnessResourceUsage Measure(UsageDetails u) => new(checked(u.InputTokenCount + u.OutputTokenCount +
            (u.CachedInputTokenCount ?? 0) + (u.AdditionalCounts?.GetValueOrDefault("anthropic.cache_creation_input_tokens") ?? 0)), null, "PLAN");
        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (++requests > 12) throw new InvalidOperationException("Request budget exhausted.");
            await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
            {
                if (update.AdditionalProperties?["dougong.terminal-signal"] is true)
                    Bills.Add(Measure(update.Contents.OfType<UsageContent>().Single().Details).Tokens ?? throw new InvalidDataException("Missing usage."));
                yield return update;
            }
        }
    }

    private Task<HarnessEvolutionPlan?> Plan(HarnessHealthWindow window, CancellationToken ct)
    {
        var development = window.Samples.Select(s => ReadEvent(s.Id).Input).Distinct().ToArray();
        var reserve = Directory.EnumerateFiles(Path.Combine(root, "roles"))
            .Where(f => Path.GetFileName(f).Length == 64 && File.ReadAllText(f) == "reserve").Select(f => Path.GetFileName(f))
            .Where(id => !File.Exists(PathFor("claimed", id))).Order(StringComparer.Ordinal).Take(2).ToArray();
        if (development.Length < 2 || reserve.Length != 2) return Task.FromResult<HarnessEvolutionPlan?>(null);
        if (development.Intersect(reserve).Any()) throw new InvalidDataException();
        var set = NewId();
        foreach (var id in reserve) Put(PathFor("claimed", id), Encoding.UTF8.GetBytes(set));
        var plan = new HarnessEvolutionPlan(Name, set, "package-v1", development.Select(TaskFor).ToArray(), reserve.Select(TaskFor).ToArray())
        {
            Repeats = 1,
            MaximumRounds = 1,
            MaximumTaskExecutions = 24,
            MaximumCampaignTokens = 3_000_000,
            MaximumCampaignCost = null,
            Currency = "PLAN",
            Timeout = TimeSpan.FromHours(1),
            ValidationEvidenceIds = reserve,
            Gates = new() { MinimumDevelopmentQualityGain = .05m, MaximumDurationRatio = 1.5m, MaximumTokenRatio = 1.25m, RequireCostMetrics = false }
        };
        Put(PathFor("plans", set + ".json"), JsonSerializer.SerializeToUtf8Bytes(new { window, plan }));
        return Task.FromResult<HarnessEvolutionPlan?>(plan);
    }

    private Observation ReadEvent(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException();
        var row = JsonSerializer.Deserialize<Observation>(File.ReadAllBytes(PathFor("events", id + ".json")))!;
        using var report = JsonDocument.Parse(File.ReadAllBytes(PathFor("reports", id + ".json")));
        var data = report.RootElement;
        if (row.Input.Length != 64 || !row.Input.All(char.IsAsciiHexDigitUpper) ||
            data.GetProperty("task").GetProperty("Id").GetString() != row.Input ||
            data.GetProperty("Binding").Deserialize<HarnessBundleBinding>() != row.Binding ||
            !JsonElement.DeepEquals(data.GetProperty("score"), JsonSerializer.SerializeToElement(row.Score)) ||
            row.Id != id || row.Binding.SessionId != id || row.Score.EvidenceId != id ||
            File.ReadAllText(PathFor("roles", row.Input)) != "serving") throw new InvalidDataException();
        return row;
    }

    private async Task Monitor(bool once, CancellationToken ct)
    {
        using var lease = new FileStream(Path.Combine(root, "monitor.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var engine = new AutoHarness(store, client, this, Usage.Measure, Path.Combine(root, "deliveries"));
        var worker = new ContinuousAutoHarness(store, engine, Name, Plan, 10, 3, [Tool]);
        HarnessCycle? last = null;
        var events = Directory.CreateDirectory(Path.Combine(root, "events"));
        do
        {
            var changed = false;
            foreach (var file in events.GetFiles("*.json").OrderBy(f => f.LastWriteTimeUtc).ThenBy(f => f.Name, StringComparer.Ordinal))
            {
                var id = Path.GetFileNameWithoutExtension(file.Name);
                var ack = PathFor("processed", id);
                if (File.Exists(ack)) continue;
                var row = ReadEvent(id);
                await worker.RecordAsync(new(id, row.Binding, row.Score.Passed, id), ct);
                Put(ack, []);
                changed = true;
            }
            HarnessCycle cycle;
            try { cycle = await worker.AdvanceAsync(ct); }
            catch (Exception ex) when (!once && !ct.IsCancellationRequested && ex is IOException or TimeoutException or HttpRequestException)
            {
                Console.Error.WriteLine($"monitor retry: {ex.GetType().Name}");
                last = null;
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
                continue;
            }
            Terminal.Output.Line(JsonSerializer.Serialize(cycle));
            if (changed || last != cycle)
            {
                HarnessArchive.Save(root, cycle);
            }
            last = cycle;
            if (!once) await Task.Delay(TimeSpan.FromSeconds(30), ct);
        } while (!once);
    }
}
