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
    internal HarnessProjectCatalog? Projects { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal HarnessEditCatalog? Edits { get; init; }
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
        if (options.Projects != null) names.Add("behavior");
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

    private async Task<string> Register(HarnessExample item, bool reserved, CancellationToken ct, bool transfer = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(item.Key); ArgumentException.ThrowIfNullOrWhiteSpace(item.Prompt);
        if (item.Prompt.Length > 16384 || item.Key.Length > 256 || item.Reference.Length > 524288) throw new ArgumentException("Example exceeds limits.");
        if (!contract.Rubric.Grade(item.Reference, item.Reference, "input").All(c => c.Passed)) throw new InvalidDataException();
        if (options.Projects != null) _ = options.Projects.Start(item);
        if (options.Edits != null) _ = options.Edits.Start(item);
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
        if (reserved && !transfer) await HarnessFiles.Publish(Path.Combine(Root, "reserved", id + ".json"), id, ct);
        return id;
    }

    /// <summary>Compare the original and promoted snapshots once on new project domains.
    /// Fresh examples are permanently reserved, never added to the monitoring or optimization pool.</summary>
    public async Task<HarnessEvolutionResult> EvaluateProjectTransferAsync(string parentRun,
        IReadOnlyDictionary<string,string> projectDomains, CancellationToken ct = default)
    {
        var catalog = options.Projects ?? throw new InvalidOperationException("Project catalog required.");
        var domains = new Dictionary<string,string>(projectDomains, StringComparer.Ordinal);
        if (domains.Count is < 2 or > 12 || domains.Values.Distinct().Count() < 2 || domains.ContainsValue("development"))
            throw new ArgumentException("Supply 2-12 new projects covering at least two distinct domains.");
        foreach (var domain in domains.Values) HarnessBundleRules.CheckName(domain);
        var journal = await store.ReadRunJournalAsync(parentRun, ct);
        var previous = journal.GetProperty("result").Deserialize<HarnessEvolutionResult>(Json);
        var active = await ActiveAsync(ct);
        if (journal.GetProperty("plan").GetProperty("evaluatorId").GetString() != contract.Digest ||
            journal.GetProperty("parentRun").ValueKind != JsonValueKind.Null ||
            previous?.Outcome != HarnessEvolutionOutcome.ValidatedCandidate || previous.Candidate == null ||
            active?.Version != previous.Candidate || active.PreviousVersion != previous.Original)
            throw new InvalidOperationException("Expected the original campaign of the active validated project.");
        var items = domains.Keys.Select(catalog.Example).ToArray();
        using var lease = await HarnessFiles.Lock(Path.Combine(Root,"transfer.lock"),ct);
        if (items.Any(item=>File.Exists(FileFor(Hash(item.Key)))))
            throw new InvalidOperationException("Transfer inputs must be unused.");
        var tasks = new List<HarnessEvaluationTask>();
        var groups = new Dictionary<string,string>();
        foreach (var pair in domains.Zip(items))
        {
            var id = await Register(pair.Second,true,ct,transfer:true);
            tasks.Add(new(id,pair.Second.Prompt));
            groups.Add(id,pair.First.Value);
        }
        var engine = new HarnessEvolutionEngine(store,new AutonomousHarnessPlanner(client,meter,"PLAN",[]),new Replay(this));
        return await engine.EvaluateTransferAsync(parentRun,"development",Guid.NewGuid().ToString("N"),
            contract.Digest,tasks,tasks.Select(t=>t.Id).ToArray(),groups,ct);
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
            Goal = options.Goal,
            ValidationEvidenceIds = held.Select(t => t.Id).ToArray(),
            Repeats = 1,
            MaximumRounds = 1,
            MaximumTaskExecutions = 24,
            MaximumCampaignTokens = 3000000 - contract.Tokens - (options.Projects?.AuthorTokens ?? 0),
            MaximumCampaignCost = null,
            Currency = "PLAN",
            Timeout = TimeSpan.FromHours(1) - TimeSpan.FromSeconds((double)(options.Projects?.AuthorSeconds ?? 0)),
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
        var edit = options.Edits?.Start(task);
        var project = options.Projects?.Start(task);
        if (project != null) project.ReviewBeforeSubmit = HarnessWorkflowPolicy.Read(session.Bundle).EditSequence;
        usage.Project=project;
        HarnessWorkflowResult run;
        try
        {
            run = await session.RunWorkflowAsync(new(session.Binding.SessionId, id, [], task.Prompt, 12), usage, project?.Tools ?? edit?.Tools ?? tools(task.Key), approver,
                authorizeOutput: r => options.LosslessTool != null && r.ToolId == options.LosslessTool && (project == null || project.Receipt != null && r.Result?.Content.GetRawText() == project.Receipt)
                    && (edit == null || edit.Verified && r.Result?.Content.GetRawText() == task.Reference), ct: deadline.Token).WaitAsync(deadline.Token);
        }
        catch(Exception error) when(project?.IsOpen==true && error is not OutOfMemoryException)
        {
            await HarnessFiles.Publish(Path.Combine(Root,"interrupted",id+".json"),
                new {id,session.Binding,task.Key,errorType=error.GetType().Name,project.Shared,project.Submissions,
                    project.Learned,usage.Requests,usage.Limits,usage.Bills,usage.Truncated},CancellationToken.None);
            throw;
        }
        if (project?.IsOpen==true)
        {
            // Snapshot before independent grading. Never project stored diagnostics back into the prompt.
            await HarnessFiles.Publish(Path.Combine(Root,"attempts",id+".json"),
                new {id,session.Binding,task.Key,project.Shared,project.Submissions,project.Learned,
                    usage.Requests,usage.Limits,usage.Bills,usage.Truncated,run.Trace,run.NativeText},CancellationToken.None);
        }
        var trace = run.Trace;
        var checks = contract.Rubric.Grade(project?.Receipt ?? task.Reference, run.Output, id).ToList();
        int? behaviorPassed = null;
        bool verifiedDeliveryMismatch = false;
        if (project != null)
        {
            var valid = project.Receipt is { } receipt && trace.Calls.Count >= 2 &&
                trace.Calls.All(c=>c.Outcome==ToolCallOutcome.Succeeded) &&
                trace.Calls[0].ToolId==HarnessProjectCatalog.Read && trace.Calls[^1].ToolId==HarnessProjectCatalog.Stage &&
                trace.Calls[^1].ContentHash==Hash(receipt);
            if (valid)
            {
                var file = Path.Combine(Root,"projects",id+".json");
                await HarnessFiles.Publish(file,project.Submitted!,deadline.Token);
                var saved = await Read<Dictionary<string,string>>(file,deadline.Token);
                valid = saved.SequenceEqual(project.Submitted!);
                if (valid) behaviorPassed = project.Check(deadline.Token);
            }
            checks.Add(new("source",valid,id));
            checks.Add(new("behavior",valid && behaviorPassed==project.Count,id));
            if (valid && project.Count > 0 && project.Generated.Count > 0)
                checks.Add(new("stable-probes",project.ProbesReplayed,id));
            if(options.Projects?.Protocol is {} protocol)
            {
                bool verified=valid && protocol.Verify(trace,Hash(project.Receipt!),project.Rejections);
                checks.Add(new("tool-path",verified,id));
                await HarnessFiles.Publish(Path.Combine(Root,"tool-paths",id+".json"),
                    new {protocol.Digest,protocol.Steps,project.Rejections,verified},deadline.Token);
            }
            if (options.Projects?.Dependencies is { } dependencies)
            {
                bool linked = valid && project.Linked(dependencies, trace);
                checks.Add(new("tool-data",linked,id));
                await HarnessFiles.Publish(Path.Combine(Root,"tool-data",id+".json"),
                    new {dependencies.Digest,dependencies.Links,linked},deadline.Token);
            }
            if (options.Projects?.Recovery is { } recovery)
            {
                var decision = recovery.Diagnose(trace,project.Rejections,valid ? Hash(project.Receipt!) : null);
                verifiedDeliveryMismatch = decision is {Stage:"delivery", MayDeliver:true};
                checks.Add(new("recovery",decision.MayDeliver && decision.FirstDivergence == null,id));
                await HarnessFiles.Publish(Path.Combine(Root,"recovery",id+".json"),
                    new { recovery.Digest, decision },deadline.Token);
            }
            if (project.Generated.Count > 0)
            {
                checks.Add(new("boundary",valid && project.BoundaryPassed==project.Generated.Count,id));
                await HarnessFiles.Publish(Path.Combine(Root,"boundaries",id+".json"),
                    new {project.Shared,project.Submissions,project.Learned,
                        repairMatches=project.Learned?.Source!=null ? project.Learned.EvidenceIds.Length : project.ActiveRepair?.Matches,localEdit=project.ActiveRepair?.Used,usage.Limits,project.Generated,project.Discovered,project.Faults,project.DraftDigest,project.DraftMatched,project.CorrectedAttempts,project.BoundaryPassed,project.ReviewBeforeSubmit,project.Decisions},deadline.Token);
            }
        }
        else if (edit != null)
        {
            var valid = edit.Verified && trace.Calls.Count >= 2 &&
                trace.Calls.All(c => c.Outcome == ToolCallOutcome.Succeeded) &&
                trace.Calls[0].ToolId == HarnessEditCatalog.Read &&
                trace.Calls[^1].ToolId == HarnessEditCatalog.Stage && trace.Calls[^1].ContentHash == Hash(task.Reference);
            if (valid)
            {
                var folder = Directory.CreateDirectory(Path.Combine(Root,"patches")).FullName;
                var file = Path.Combine(folder,id+".cs");
                await HarnessFiles.WriteNew(file,Encoding.UTF8.GetBytes(edit.Staged!),ct);
                valid = (await File.ReadAllBytesAsync(file,ct)).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(edit.Staged!));
            }
            checks.Add(new("source",valid,id));
        }
        else if (options.LosslessTool is { } tool)
            checks.Add(new("source", trace.Calls is [var call] && call.ToolId == tool &&
                call.Outcome == ToolCallOutcome.Succeeded && call.ContentHash == Hash(task.Reference), id));
        watch.Stop();
        var measured = usage.Requests > 0 && usage.Requests == trace.Requests && usage.Bills.Count == trace.Requests;
        var complete = measured && !usage.Truncated && trace.Outcome == AgentRunOutcome.Completed;
        var pass = complete && session.AcceptCompletion(trace.Outcome, checks);
        var fenced = complete && contract.Rubric.RequireJson && !checks.All(c => c.Passed) &&
            HarnessJsonTasks.Unwrap(run.NativeText) is { } body &&
            contract.Rubric.Grade(task.Reference, body, id).All(c => c.Passed);
        var score = new HarnessTaskEvaluation(complete, pass, checks, new(pass ? 1 : 0, (decimal)watch.Elapsed.TotalSeconds,
            new(measured ? usage.Bills.Sum() : null, null, "PLAN")), string.Join(", ", checks.Where(c => !c.Passed).Select(c => c.Name + " failed")) + (pass ? "" : " Goal: " + options.Goal), id)
        { ProbePasses = project?.ProbePasses, PrivateCases = project?.Count, ProbesReplayed = project?.ProbesReplayed == true, ExecutionEvidence = JsonSerializer.SerializeToElement(new { trace, usage.Bills, usage.Truncated, verifiedJsonFence = fenced, verifiedDeliveryMismatch, isolatedEdit = edit != null, rejectedEdits = edit?.Rejections ?? project?.Rejections, projectTask = project != null, openVerifier = project?.IsOpen == true, behaviorPassed, behaviorTotal = project?.Count, boundaryTotal=project?.Generated.Count, boundaryPassed=project?.BoundaryPassed }, Json) };
        await HarnessFiles.Publish(Path.Combine(Root, "executions", id + ".json"), new { run.Output, run.NativeText, session.Binding, score }, ct);
        return new(run.Output, score, session.Binding, false);
    }

    private sealed class Meter(IChatClient client, Func<UsageDetails, HarnessResourceUsage> measure) : DelegatingChatClient(client)
    {
        internal HarnessProjectCatalog.Attempt? Project;
        internal List<int> Limits {get;}=[];
        internal int Requests;
        internal bool Truncated;
        internal List<long> Bills { get; } = [];
        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (++Requests > 12) throw new InvalidOperationException("Request limit reached.");
            if (Project?.ActiveRepair is {} repair && Project.Submitted==null && Project.Rejections<2)
            {
                options=options?.Clone() ?? new();
                int limit=Math.Min(options.MaxOutputTokens??8192,repair.Limit(Bills.Sum(),Project.Rejections));
                options.MaxOutputTokens=limit;
                Limits.Add(limit);
            }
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
