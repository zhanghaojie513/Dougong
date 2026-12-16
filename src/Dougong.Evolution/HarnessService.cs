using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Dougong.Agent;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution;

/// <summary>Use one private directory per deployment. ConfigurationId identifies model, endpoint and host tool versions.</summary>
public sealed record HarnessServiceOptions(string Directory, string ConfigurationId, string Goal,
    HarnessBundle Baseline, HarnessCalibration Calibration, string? LosslessTool = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<HarnessComparison> Comparisons { get; init; } = [];
}

/// <summary>Host-owned immutable reference and replay key. Only enroll inputs authorized for local retention and replay.</summary>
public sealed record HarnessExample(string Key, string Prompt, string Reference);
public sealed record HarnessReply(string Output, HarnessTaskEvaluation Evaluation, HarnessBundleBinding Binding, bool Recorded);

/// <summary>One deployment: generate and calibrate checks, serve pinned sessions, evaluate and supervise changes.</summary>
public sealed class HarnessService
{
    private sealed record Contract(string Identity, HarnessRubric Rubric, long Tokens, string Digest);
    private sealed record Entry(HarnessExample Example, bool Reserved);
    private sealed class Replay(HarnessService owner) : IHarnessBundleEvaluator
    {
        public Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest request, CancellationToken ct)
            => owner.EvaluateAsync(request, ct);
    }
    private static readonly JsonSerializerOptions Json = HarnessBundleRules.Json;
    private readonly HarnessBundleStore store;
    private readonly ContinuousAutoHarness monitor;
    private readonly HarnessServiceOptions options;
    private readonly Contract contract;
    private readonly IChatClient client;
    private readonly Func<UsageDetails, HarnessResourceUsage> meter;
    private readonly Func<string, IEnumerable<IAgentTool>> tools;
    private readonly IToolApprover approver;
    private string Root => options.Directory;
    private string Name => options.Baseline.Name;
    private static string Hash(string value) => HarnessFiles.Hash(Encoding.UTF8.GetBytes(value));
    private static string Digest(object value) => HarnessFiles.Hash(JsonSerializer.SerializeToUtf8Bytes(value, Json));
    private static async Task<T> Read<T>(string path, CancellationToken ct) where T : class =>
        JsonSerializer.Deserialize<T>(await HarnessFiles.ReadBounded(path, 8 * 1024 * 1024, ct), Json) ?? throw new InvalidDataException();

    private HarnessService(HarnessServiceOptions config, Contract frozen, HarnessBundleStore bundles, IChatClient model,
        Func<UsageDetails, HarnessResourceUsage> measure, Func<string, IEnumerable<IAgentTool>> factory, IToolApprover approvals)
    {
        options = config; contract = frozen; store = bundles; client = model; meter = measure; tools = factory; approver = approvals;
        var engine = new AutoHarness(store, client, new Replay(this), meter, Path.Combine(Root, "delivery"));
        monitor = new(store, engine, Name, Plan, 10, 3, options.LosslessTool is { } id ? [id] : []);
    }

    public static async Task<HarnessService> OpenAsync(HarnessServiceOptions options, IChatClient client,
        Func<UsageDetails, HarnessResourceUsage> meter, Func<string, IEnumerable<IAgentTool>> tools, IToolApprover approver,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ConfigurationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Goal);
        ArgumentNullException.ThrowIfNull(client); ArgumentNullException.ThrowIfNull(meter);
        ArgumentNullException.ThrowIfNull(tools); ArgumentNullException.ThrowIfNull(approver);
        var baseline = HarnessBundleRules.Freeze(options.Baseline);
        var checks = HarnessBundleRules.Policy<HarnessCompletionPolicy>(baseline, HarnessAssetKind.CompletionCheck).RequiredChecks;
        if (options.Goal.Length > 8192 || HarnessBundleRules.Policy<HarnessContextPolicy>(baseline, HarnessAssetKind.ContextPolicy).MaximumOutputTokens > 8192 ||
            options.LosslessTool is { } id && !HarnessBundleRules.Policy<HarnessToolPolicy>(baseline, HarnessAssetKind.ToolPolicy).AllowedToolIds.Contains(id) ||
            baseline.Assets.Any(a => a.Kind == HarnessAssetKind.ExecutionExtension))
            throw new ArgumentException("Invalid service configuration.");
        var root = Directory.CreateDirectory(options.Directory).FullName;
        options = options with { Directory = root, Baseline = baseline };
        var comparisons = options.Comparisons.OrderBy(c => c.Id, StringComparer.Ordinal).ToArray();
        if (comparisons.Length > 16 || comparisons.Select(c => c.Id).Distinct().Count() != comparisons.Length)
            throw new ArgumentException("Comparison catalog must be bounded and unique.");
        foreach (var c in comparisons)
        {
            HarnessBundleRules.CheckName(c.Id);
            if (c.Id is "exact" or "terms" or "json" || string.IsNullOrWhiteSpace(c.Description) || c.Description.Length > 512 || c.Matches == null)
                throw new ArgumentException("Invalid comparison.");
        }
        var identity = Digest(new { schema = 1, options.ConfigurationId, options.Goal, baseline, options.Calibration, options.LosslessTool });
        if (comparisons.Length > 0) identity = Digest(new { identity, catalog = comparisons.Select(c => new { c.Id, c.Description }) });
        using var lease = await HarnessFiles.Lock(Path.Combine(root, "setup.lock"), ct);
        var path = Path.Combine(root, "contract.json");
        Contract contract;
        if (File.Exists(path))
        {
            contract = await Read<Contract>(path, ct);
            contract = contract with { Rubric = contract.Rubric with { Custom = comparisons.SingleOrDefault(c => c.Id == contract.Rubric.Comparison) } };
            if (contract.Identity != identity || contract.Digest != Digest(new { identity, contract.Rubric, contract.Tokens }) || contract.Tokens is <= 0 or >= 3000000)
                throw new InvalidDataException("Deployment contract changed.");
        }
        else
        {
            if (Directory.Exists(Path.Combine(root, "store"))) throw new InvalidDataException("Missing contract for existing service.");
            var generated = await HarnessRubric.Generate(options.Goal, client, meter, root, comparisons, ct);
            contract = new(identity, generated.Rubric, generated.Tokens, Digest(new { identity, generated.Rubric, generated.Tokens }));
        }
        contract.Rubric.Calibrate(options.Calibration);
        var names = contract.Rubric.Grade(options.Calibration.Reference, options.Calibration.Reference, "setup").Select(c => c.Name).ToList();
        if (options.LosslessTool != null) names.Add("source");
        if (checks.Except(names).Any()) throw new InvalidDataException("Generated evaluator lacks mandatory checks.");
        if (!File.Exists(path)) await HarnessFiles.Publish(path, contract, ct);
        var store = new HarnessBundleStore(Path.Combine(root, "store"));
        if (await store.GetActiveAsync(baseline.Name, ct) == null)
            await store.ActivateAsync(await store.ImportAsync(baseline, ct), 0, "Calibrated baseline", ct);
        return new(options, contract, store, client, meter, tools, approver);
    }

    public Task<HarnessCycle> AdvanceAsync(CancellationToken ct = default) => monitor.AdvanceAsync(ct);
    public Task RunAsync(TimeSpan interval, Action<HarnessCycle> observer, CancellationToken ct) => monitor.RunAsync(interval, observer, ct);
    public Task<HarnessBundleActivation?> ActiveAsync(CancellationToken ct = default) => store.GetActiveAsync(Name, ct);

    private string FileFor(string id) => Path.Combine(Root, "examples", id + ".json");
    private async Task<Entry> VerifiedEntry(string id, CancellationToken ct)
    {
        var item = await Read<Entry>(FileFor(id), ct);
        if (Hash(item.Example.Key) != id || Digest(item) != await Read<string>(Path.Combine(Root, "digests", id + ".json"), ct))
            throw new InvalidDataException("Replay input changed after enrollment.");
        return item;
    }

    private async Task<string> Register(HarnessExample item, bool reserved, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(item.Key); ArgumentException.ThrowIfNullOrWhiteSpace(item.Prompt);
        if (item.Prompt.Length > 16384 || item.Key.Length > 256 || item.Reference.Length > 524288) throw new ArgumentException("Example exceeds limits.");
        if (!contract.Rubric.Grade(item.Reference, item.Reference, "input").All(c => c.Passed)) throw new InvalidDataException();
        var id = Hash(item.Key);
        using var lease = await HarnessFiles.Lock(Path.Combine(Root, "examples.lock"), ct);
        var entry = new Entry(item, reserved);
        if (File.Exists(FileFor(id)))
        {
            if (reserved || await VerifiedEntry(id, ct) != entry) throw new InvalidOperationException("Input already assigned.");
            return id;
        }
        var markers = new List<string> { "prompt-" + Hash(item.Prompt.Trim()) };
        // Many distinct classification tasks can legitimately share a label.
        if (options.LosslessTool != null) markers.Add("answer-" + Hash(item.Reference.Trim()));
        foreach (var token in markers)
        {
            var marker = Path.Combine(Root, "seen", token);
            if (File.Exists(marker)) throw new InvalidOperationException("Duplicate input or reference.");
        }
        foreach (var token in markers) await HarnessFiles.Publish(Path.Combine(Root, "seen", token), id, ct);
        await HarnessFiles.Publish(Path.Combine(Root, "digests", id + ".json"), Digest(entry), ct);
        await HarnessFiles.Publish(FileFor(id), entry, ct);
        if (reserved) await HarnessFiles.Publish(Path.Combine(Root, "reserved", id + ".json"), id, ct);
        return id;
    }

    public async Task ReserveAsync(HarnessExample item, CancellationToken ct = default) => _ = await Register(item, true, ct);

    public async Task<HarnessReply> ServeAsync(string sessionId, HarnessExample item, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        var id = await Register(item, false, ct);
        var session = await store.BindSessionAsync(Hash(sessionId), Name, ct);
        var reply = await Execute(session, item, Guid.NewGuid().ToString("N"), ct);
        var score = reply.Evaluation;
        await HarnessFiles.Publish(Path.Combine(Root, "feedback", score.EvidenceId + ".json"), new { id, session.Binding, score }, ct);
        var recorded = await monitor.RecordAsync(new(id, session.Binding, score.Passed, score.EvidenceId), ct);
        return reply with { Recorded = recorded };
    }

    private async Task<HarnessEvolutionPlan?> Plan(HarnessHealthWindow window, CancellationToken ct)
    {
        var dir = Path.Combine(Root, "reserved");
        if (!Directory.Exists(dir)) return null;
        var files = Directory.GetFiles(dir, "*.json").Order(StringComparer.Ordinal).Take(2).ToArray();
        if (files.Length != 2) return null;
        var dev = new List<HarnessEvaluationTask>(); var held = new List<HarnessEvaluationTask>();
        foreach (var row in window.Samples)
        {
            var entry = await VerifiedEntry(row.Id, ct);
            var feedback = await Read<JsonDocument>(Path.Combine(Root, "feedback", row.EvidenceId + ".json"), ct);
            using (feedback)
            {
                var data = feedback.RootElement;
                if (entry.Reserved || data.GetProperty("id").GetString() != row.Id || !data.GetProperty("score").GetProperty("completed").GetBoolean()) return null;
            }
            dev.Add(new(row.Id, entry.Example.Prompt));
        }
        foreach (var file in files)
        {
            var id = Path.GetFileNameWithoutExtension(file);
            var entry = await VerifiedEntry(id, ct);
            if (!entry.Reserved || Hash(entry.Example.Key) != id) throw new InvalidDataException();
            held.Add(new(id, entry.Example.Prompt));
        }
        var set = Guid.NewGuid().ToString("N");
        var plan = new HarnessEvolutionPlan(Name, set, contract.Digest, dev, held)
        {
            ValidationEvidenceIds = held.Select(t => t.Id).ToArray(),
            Repeats = 1,
            MaximumRounds = 1,
            MaximumTaskExecutions = 24,
            MaximumCampaignTokens = 3000000 - contract.Tokens,
            MaximumCampaignCost = null,
            Currency = "PLAN",
            Timeout = TimeSpan.FromHours(1),
            Gates = new() { MinimumDevelopmentQualityGain = .05m, MaximumDurationRatio = 1.5m, MaximumTokenRatio = 1.25m, RequireCostMetrics = false }
        };
        var dest = Directory.CreateDirectory(Path.Combine(Root, "frozen", set)).FullName;
        await HarnessFiles.Publish(Path.Combine(dest, "plan.json"), plan, ct);
        foreach (var file in files) File.Move(file, Path.Combine(dest, Path.GetFileName(file)));
        return plan;
    }

    private async Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest request, CancellationToken ct)
    {
        var example = (await VerifiedEntry(request.Task.Id, ct)).Example;
        if (Hash(example.Key) != request.Task.Id || request.Task.Prompt != example.Prompt || await store.ReadAsync(request.Version, ct) is not { } bundle)
            throw new InvalidDataException();
        var session = new PinnedHarnessSession(new(request.TrialId, request.Version, 1), bundle);
        return (await Execute(session, example, request.TrialId, ct)).Evaluation;
    }

    private async Task<HarnessReply> Execute(PinnedHarnessSession session, HarnessExample task, string id, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(420));
        var usage = new Meter(client, meter);
        var watch = Stopwatch.StartNew();
        var run = await session.RunWorkflowAsync(new(session.Binding.SessionId, id, [], task.Prompt, 12), usage, tools(task.Key), approver,
            authorizeOutput: r => options.LosslessTool != null && r.ToolId == options.LosslessTool, ct: deadline.Token).WaitAsync(deadline.Token);
        watch.Stop();
        var trace = run.Trace;
        var checks = contract.Rubric.Grade(task.Reference, run.Output, id).ToList();
        if (options.LosslessTool is { } tool)
            checks.Add(new("source", trace.Calls is [var call] && call.ToolId == tool &&
                call.Outcome == ToolCallOutcome.Succeeded && call.ContentHash == Hash(task.Reference), id));
        var measured = usage.Requests > 0 && usage.Requests == trace.Requests && usage.Bills.Count == trace.Requests;
        var complete = measured && !usage.Truncated && trace.Outcome == AgentRunOutcome.Completed;
        var pass = complete && session.AcceptCompletion(trace.Outcome, checks);
        var score = new HarnessTaskEvaluation(complete, pass, checks, new(pass ? 1 : 0, (decimal)watch.Elapsed.TotalSeconds,
            new(measured ? usage.Bills.Sum() : null, null, "PLAN")), string.Join(", ", checks.Where(c => !c.Passed).Select(c => c.Name + " failed")) + (pass ? "" : " Goal: " + options.Goal), id)
        { ExecutionEvidence = JsonSerializer.SerializeToElement(new { trace, usage.Bills, usage.Truncated }, Json) };
        await HarnessFiles.Publish(Path.Combine(Root, "executions", id + ".json"), new { run.Output, session.Binding, score }, ct);
        return new(run.Output, score, session.Binding, false);
    }

    private sealed class Meter(IChatClient client, Func<UsageDetails, HarnessResourceUsage> measure) : DelegatingChatClient(client)
    {
        internal int Requests;
        internal bool Truncated;
        internal List<long> Bills { get; } = [];
        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (++Requests > 12) throw new InvalidOperationException("Request limit reached.");
            long? bill = null;
            await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
            {
                Truncated |= update.FinishReason == ChatFinishReason.Length;
                foreach (var content in update.Contents.OfType<UsageContent>())
                {
                    var value = measure(content.Details);
                    if (value is not { Currency: "PLAN", Tokens: > 0 } || bill != null) throw new InvalidDataException("Missing or ambiguous usage.");
                    bill = value.Tokens; Bills.Add(bill.Value);
                }
                yield return update;
            }

        }
    }
}
