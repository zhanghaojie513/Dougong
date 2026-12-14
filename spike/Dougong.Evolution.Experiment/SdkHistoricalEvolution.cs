using System.Text.Json;
using Dougong.Agent;
using Dougong.Ai;
using Dougong.Evolution;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    // Persistent store and a stable dataset ID: new run directories must not reset holdout claims.
    private const string SdkHistorySet = "expanded-history-04EF7082-sdk-acceptance-v1";
    internal static async Task<int> RunSdkHistoryAsync(bool model, CancellationToken ct, bool reliable = false)
    {
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "Dougong.slnx"))) repo = repo.Parent;
        if (repo is null) throw new IOException("Repository missing");
        var corpus = Path.Combine(repo.FullName, "spike", "Dougong.Evolution.Experiment", "corpus-next");
        var bytes = await File.ReadAllBytesAsync(Path.Combine(corpus, "catalog.json"), ct);
        using var document = JsonDocument.Parse(bytes);
        ValidateExpandedCatalog(document.RootElement, ByteHash(bytes));
        var taskList = new List<CorpusTask>();
        foreach (var definition in document.RootElement.GetProperty("Tasks").EnumerateArray())
            taskList.Add(await LoadCorpusTaskAsync(repo.FullName, corpus, definition, ct, definition.GetProperty("Split").GetString()!));
        var baseDir = Path.Combine(repo.FullName, "artifacts", "evolution-sdk", "history");
        Directory.CreateDirectory(baseDir);
        using var runLock = new FileStream(Path.Combine(baseDir, "run.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var dir = Path.Combine(baseDir, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + (reliable ? model ? "-v2-run-" : "-v2-check-" : model ? "-run-" : "-check-") + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        Console.WriteLine("SDK HISTORY: " + dir);
        var tasks = taskList.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var development = taskList.Where(t => t.Definition.GetProperty("Split").GetString() == "development").Select(t => new SkillEvolutionTask(t.Id, t.Contract)).ToArray();
        var validation = taskList.Where(t => t.Definition.GetProperty("Split").GetString() == "validation").Select(t => new SkillEvolutionTask(t.Id, t.Contract)).ToArray();
        var plan = new SkillEvolutionPlan("repository-repair", SdkHistorySet, reliable ? "historical-corpus-sdk.v2" : "historical-corpus-sdk.v1", development, validation)
        {
            MaximumRounds = reliable ? 3 : 1, Repeats = 1, MaximumTaskExecutions = reliable ? 24 : 16,
            Timeout = TimeSpan.FromMinutes(55), AllowShorterTie = false, Promotion = SkillPromotionMode.Automatic,
        };
        await SaveAsync(dir, "plan.json", new { Schema = reliable ? "sdk-historical-plan.v2" : "sdk-historical-plan.v1", PreviousBatch = "20261209-070033-run-f1daa7f0 retained; no imputation or pooled scores", Plan = plan, ModelRequested = model,
            CatalogSha256 = ByteHash(bytes), InitialSkillHash = Program.Hash(Skill),
            RunnerHash = ByteHash(await File.ReadAllBytesAsync(typeof(Program).Assembly.Location, ct)),
            SdkHash = ByteHash(await File.ReadAllBytesAsync(typeof(SkillEvolutionEngine).Assembly.Location, ct)),
            AgentHash = ByteHash(await File.ReadAllBytesAsync(typeof(LoopAgentRuntime).Assembly.Location, ct)),
            AiHash = ByteHash(await File.ReadAllBytesAsync(typeof(ChatClientFactory).Assembly.Location, ct)),
            PerTask = new { Seconds = reliable ? 420 : 180, SubmitAfterSeconds = reliable ? 180 : int.MaxValue, SubmitAtRequest = reliable ? 11 : 12, SubmitOutputTokens = reliable ? 256 : 8192, Requests = 12, OutputTokens = 8192, Builds = 2, PublicVerifications = 2,
                SyntaxGuard = true, AtomicEdits = true, ExplicitSubmission = true, CompilationPrecheck = false, DiagnosticContext = false },
            Rule = "One fixed run, no retries, no candidate feedback from reserved validation. Incomplete baselines stop generation. Existing final holdout stays sealed. Promotion affects only the persistent isolated SDK history store. Bare run omits only the Skill tool, catalogue and Skill-loading instructions. A submitted compilable/behavioral failure is scored; unsubmitted/provider/timeout/host failures remain incomplete.",
        }, ct);
        var snapshot = Path.Combine(dir, "source-snapshot"); Directory.CreateDirectory(snapshot);
        foreach (var file in Directory.GetFiles(Path.Combine(repo.FullName, "spike", "Dougong.Evolution.Experiment")).Where(p => p.EndsWith(".cs", StringComparison.Ordinal) || p.EndsWith(".csproj", StringComparison.Ordinal)))
            File.Copy(file, Path.Combine(snapshot, Path.GetFileName(file)));
        await File.WriteAllBytesAsync(Path.Combine(snapshot, "catalog.json"), bytes, ct);
        var tools = new List<Check>();
        tools.AddRange(await CheckCorpusBoundaryAsync(Path.Combine(dir, "tool-controls"), ct));
        tools.AddRange(await CheckAtomicEditsAsync(Path.Combine(dir, "edit-controls"), ct));
        tools.AddRange(await CheckSyntaxEditsAsync(Path.Combine(dir, "syntax-controls"), ct));
        if (reliable) tools.AddRange(await CheckClockSubmissionAsync(Path.Combine(dir, "clock-controls"), ct));
        tools.AddRange(await CheckSubmissionAsync(Path.Combine(dir, "submission-controls"), ct));
        await SaveAsync(dir, "tool-controls.json", tools, ct);
        var valid = tools.All(t => t.Passed);
        var controls = new List<object>();
        foreach (var task in taskList)
        foreach (var (label, source) in new[] { ("before", task.BeforeSource), ("fixed", task.FixedSource) })
        {
            var work = Path.Combine(dir, "controls", task.Id, label);
            await PrepareCorpusAsync(work, task, source, ct);
            foreach (var cases in new[] { "public", "acceptance" })
            {
                var checks = await VerifyCorpusAsync(work, task, cases, ct);
                var expected = label == "before" ? task.Definition.GetProperty("ExpectedBeforeFailures").GetProperty(cases).EnumerateArray().Select(x => x.GetString()!).ToArray() : [];
                var passed = checks.Where(c => !c.Passed).Select(c => c.Name).SequenceEqual(expected);
                valid &= passed;
                controls.Add(new { Task = task.Id, Revision = label, Cases = cases, Passed = passed, Checks = checks });
            }
        }
        await SaveAsync(dir, "controls.json", new { Passed = valid, Controls = controls }, ct);
        if (!valid) return 2;
        if (!model) { Console.WriteLine("SDK HISTORY CHECK: controls passed; no model calls"); return 0; }
        var error = ChatClientFactory.TryResolve(null, out var catalog, out _);
        if (error is not null || catalog is null) throw new ArgumentException("Provider configuration missing");
        var config = catalog.Selected;
        if (config.Model != "mimo-v2.6-flash" || config.Protocol != ChatProtocol.AnthropicMessages || config.ReasoningEffort is not null)
            throw new ArgumentException("Use Flash / Anthropic / no reasoning_effort");
        if (reliable)
        {
            // A fresh directory cannot quietly retry the fixed v2 batch after observing results.
            await using var claim = new FileStream(Path.Combine(baseDir, "batch-v2.claim.json"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await JsonSerializer.SerializeAsync(claim, new { Directory = dir, FrozenPlanHash = ByteHash(await File.ReadAllBytesAsync(Path.Combine(dir, "plan.json"), ct)), StartedAt = DateTimeOffset.UtcNow }, Program.Json, ct);
            await claim.FlushAsync(ct); claim.Flush(true);
        }
        var store = new SkillVersionStore(Path.Combine(baseDir, "store"));
        var original = await store.ImportAsync(Skill, ct);
        var active = await store.GetActiveAsync(original.Name, ct);
        if (active is null) active = await store.ActivateAsync(original, 0, "Initial historical baseline in isolated store", ct);
        if (active.Version != original) throw new InvalidOperationException("Isolated store already changed; review the prior result instead of resetting it");
        var old = await store.BindSessionAsync("history-before-evolution", original.Name, ct);
        var ledger = new UsageLedger();
        var generatorLog = Path.Combine(dir, "generator"); Directory.CreateDirectory(generatorLog);
        using var http = new HttpClient(new TransportTraceHandler(generatorLog, new SocketsHttpHandler(), "disabled")) { Timeout = TimeSpan.FromMinutes(5) };
        using var client = new RecordingClient(new UsageRecordingChatClient(ChatClientFactory.Create(config, http), ledger,
            "sdk-history-generation", config.Name, config.Model, config.Protocol), generatorLog, maximumOutputTokens: reliable ? 4096 : 8192);
        var engine = new SkillEvolutionEngine(store, new ChatSkillCandidateGenerator(client), new SdkHistoricalEvaluator(dir, tasks, reliable));
        var result = await engine.RunAsync(plan, ct);
        var current = await store.GetActiveAsync(original.Name, CancellationToken.None);
        var reopened = await store.BindSessionAsync("history-before-evolution", original.Name, CancellationToken.None);
        if (reopened.Binding != old.Binding) throw new InvalidDataException("Pinned session drifted");
        await SaveAsync(dir, "result.json", new { Schema = "sdk-historical-result.v1", Result = result,
            Active = current, OriginalSessionPinned = reopened.Binding.Version == original, GenerationUsage = ledger.Records.ToArray(),
            Model = config.Model, Protocol = config.Protocol.ToString(), ThinkingMode = "disabled", IsolatedStore = Path.Combine(baseDir, "store"),
            Claim = "Actual historical task evidence for this fixed sample; no statistical/generalization or production activation claim." }, CancellationToken.None);
        await File.WriteAllTextAsync(Path.Combine(baseDir, "latest-result.txt"), Path.Combine(dir, "result.json"), CancellationToken.None);
        Console.WriteLine($"SDK HISTORY RESULT: {result.Outcome}; {result.TaskExecutions} task executions; {result.Reason}");
        return result.Outcome is SkillEvolutionOutcome.Promoted or SkillEvolutionOutcome.NoImprovement or SkillEvolutionOutcome.ValidationRejected ? 0 : 2;
    }

    private sealed class SdkHistoricalEvaluator(string directory, IReadOnlyDictionary<string, CorpusTask> tasks, bool reliable) : ISkillTaskEvaluator
    {
        public async Task<SkillTaskResult> EvaluateAsync(SkillEvaluationRequest request, CancellationToken ct)
        {
            var task = tasks[request.Task.Id];
            if (request.Task.Prompt != task.Contract) throw new InvalidDataException("Task contract changed after freeze");
            var trial = Path.Combine(directory, "trials", request.TrialId); Directory.CreateDirectory(trial);
            await SaveAsync(trial, "request.json", new { request.RunId, request.TrialId, TaskId = task.Id, request.Version, BareModel = request.Version is null }, ct);
            try
            {
                PinnedSkillSession? pinned = null;
                if (request.Version is not null)
                {
                    var sessionStore = new SkillVersionStore(Path.Combine(trial, "skill-store"));
                    var version = await sessionStore.ImportAsync(request.SkillMarkdown!, ct);
                    if (version != request.Version) throw new InvalidDataException("SDK evaluation version mismatch");
                    await sessionStore.ActivateAsync(version, 0, "Trial-only Skill selection, separate from evolution active pointer", ct);
                    pinned = await sessionStore.BindSessionAsync(request.TrialId, version.Name, ct);
                }
                var work = Path.Combine(trial, "repair", "workspace");
                await PrepareCorpusAsync(work, task, task.BeforeSource, ct);
                var state = new RepairState(work)
                {
                    FinalRequestOnly = reliable, RepairSeconds = reliable ? 420 : 180,
                    SubmitAfterSeconds = reliable ? 180 : int.MaxValue, SubmitAtRequest = reliable ? 11 : 12,
                    TerminalSubmission = true, SubmissionDirectory = Path.Combine(trial, "handoff"), AtomicEdits = true,
                    SyntaxGuard = true, TargetFile = task.Target, ProjectFile = "Fixture.csproj", SupportFiles = task.Support.Keys.ToArray(),
                    VerifyPublic = token => VerifyCorpusAsync(work, task, "public", token),
                };
                await RunRepairSessionAsync(trial, task.BeforeSource, task.Contract, state, async (submitted, token) =>
                {
                    var sealedWork = Path.Combine(trial, "sealed-submission");
                    await PrepareCorpusAsync(sealedWork, task, submitted, token);
                    var checks = new List<HistoricalCheck>();
                    foreach (var cases in new[] { "public", "acceptance" })
                    {
                        var batch = await VerifyCorpusAsync(sealedWork, task, cases, token);
                        // Process timeout / host-output contract failure is not a scored behavioral failure.
                        if (batch.Any(c => c.Name is "execution" or "output-contract")) throw new IOException("Host verification incomplete");
                        if (batch.Any(c => c.Name == "build" && c.Actual.Contains("process-timeout", StringComparison.Ordinal))) throw new IOException("Host build timed out");
                        checks.AddRange(batch);
                    }
                    return checks.ToArray();
                }, ct, task.Id, request.SkillMarkdown, bareModel: request.Version is null, pinnedSkill: pinned);
                using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(trial, "report.json"), ct));
                var status = doc.RootElement.GetProperty("Status").GetString();
                var completed = status is "passed" or "task-failed";
                var failed = doc.RootElement.GetProperty("Checks").EnumerateArray().Where(c => !c.GetProperty("Passed").GetBoolean()).ToArray();
                var feedback = completed ? "Frozen submission host check failures: " + JsonSerializer.Serialize(failed, Program.Json) : "Unscored: " + status;
                var result = new SkillTaskResult(completed, status == "passed", feedback, Path.Combine(trial, "report.json"));
                await SaveAsync(trial, "sdk-result.json", result, CancellationToken.None);
                return result;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await SaveAsync(trial, "adapter-error.json", new { Failure = ex.GetType().Name, ex.Message }, CancellationToken.None);
                return new(false, false, "Unscored host failure: " + ex.GetType().Name, Path.Combine(trial, "adapter-error.json"));
            }
        }
    }
}
