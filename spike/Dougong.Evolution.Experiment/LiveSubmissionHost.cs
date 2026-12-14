using System.Text.Json;
using Dougong.Agent;
using Dougong.Ai;
using Dougong.Evolution;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private sealed record LiveTaskProof(string TrialDirectory, string Family, HarnessSamplePartition Partition);

    // This host owns task contracts and independent graders. Generic CLI conversations do not.
    internal static async Task<int> RunLiveSubmissionAsync(bool model, CancellationToken ct, bool diverse = false)
    {
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "Dougong.slnx"))) repo = repo.Parent;
        if (repo is null) throw new IOException("Repository missing");
        var root = Path.Combine(repo.FullName, "artifacts", "auto-harness-live", diverse ? "submission-batch-2" : "submission-batch-1");
        var dir = model ? root : Path.Combine(root, "checks", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        await using var claim = new FileStream(Path.Combine(dir, "run.claim"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        Console.WriteLine("LIVE SUBMISSION HOST: " + dir);
        var prior = Path.Combine(repo.FullName, "artifacts", "auto-harness-executable", "recovery-proof-2");
        using var proof = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(prior, "result.json"), ct));
        var originalExtension = proof.RootElement.GetProperty("OriginalPackage").Deserialize<HarnessExtensionReference>(Program.Json)!;
        var candidateExtension = proof.RootElement.GetProperty("CandidatePackage").Deserialize<HarnessExtensionReference>(Program.Json)!;
        var packages = Path.Combine(dir, "packages"); Directory.CreateDirectory(packages);
        foreach (var reference in new[] { originalExtension, candidateExtension })
        {
            File.Copy(HarnessExtensionPackages.Resolve(Path.Combine(prior, "packages"), reference), HarnessExtensionPackages.Resolve(packages, reference));
            await HarnessExtensionPackages.VerifyAsync(packages, reference, ct);
        }
        var oldPatch = proof.RootElement.GetProperty("Patch").Deserialize<SdkPatchValidationResult>(Program.Json)!;
        using var patchPlan = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(oldPatch.Directory, "plan.json"), ct));
        var plan = patchPlan.RootElement.GetProperty("plan").Deserialize<SdkPatchValidationPlan>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var patch = await File.ReadAllTextAsync(Path.Combine(oldPatch.Directory, "candidate.diff"), ct);
        if (Program.Hash(patch) != oldPatch.PatchHash) throw new InvalidDataException("Frozen candidate patch changed");
        var patchResult = await new SdkPatchValidator(Path.Combine(dir, "patch-validation")).ValidateAsync(plan, patch, ct);
        if (patchResult.Outcome != SdkPatchValidationOutcome.ReviewReady) throw new InvalidDataException("Frozen patch no longer passes validation");
        var catalogRoot = Path.Combine(repo.FullName, "spike", "Dougong.Evolution.Experiment", diverse ? "corpus-live" : "corpus-next");
        var bytes = await File.ReadAllBytesAsync(Path.Combine(catalogRoot, "catalog.json"), ct);
        using var catalog = JsonDocument.Parse(bytes);
        if (diverse) ValidateDiverseLiveCatalog(catalog.RootElement, ByteHash(bytes)); else ValidateExpandedCatalog(catalog.RootElement, ByteHash(bytes));
        var tasks = new Dictionary<string, CorpusTask>();
        foreach (var definition in catalog.RootElement.GetProperty("Tasks").EnumerateArray())
        {
            var task = await LoadCorpusTaskAsync(repo.FullName, catalogRoot, definition, ct, definition.GetProperty("Split").GetString()!);
            tasks.Add(task.Id, task);
        }
        if (diverse) await CheckDiverseLiveControlsAsync(dir, tasks, ct);
        var initial = new HarnessBundle("repository-repair", [
            new(HarnessAssetKind.SystemPrompt, "method", "Read the task and affected source. Trace the input to the incorrect behavior. Make a minimal general repair, preserve public contracts and resource bounds, and run the public examples. Use their actual results to correct failures before finishing. Do not infer behavioral success from compilation alone."),
            new(HarnessAssetKind.ContextPolicy, "context", JsonSerializer.Serialize(new HarnessContextPolicy(128000, 8192))),
            new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy(HarnessRepairTools))),
            new(HarnessAssetKind.CompletionCheck, "completion", JsonSerializer.Serialize(new HarnessCompletionPolicy(["compiled", "task"]))),
            new(HarnessAssetKind.ExecutionExtension, "execution", JsonSerializer.Serialize(originalExtension, new JsonSerializerOptions(JsonSerializerDefaults.Web))) ]);
        var candidate = initial with { Assets = initial.Assets.Select(a => a.Kind == HarnessAssetKind.ExecutionExtension
            ? a with { Content = JsonSerializer.Serialize(candidateExtension, new JsonSerializerOptions(JsonSerializerDefaults.Web)) } : a).ToArray() };
        var store = new HarnessBundleStore(Path.Combine(dir, "bundles"));
        var version = await store.ImportAsync(initial, ct); await store.ActivateAsync(version, 0, "Isolated live submission original", ct);
        var families = new Dictionary<string, HarnessSamplePartition> {
            ["workspace-gates"] = HarnessSamplePartition.Development, ["resource-base"] = HarnessSamplePartition.Development,
            ["manifest-snapshot"] = HarnessSamplePartition.Validation, ["terminal-margin"] = HarnessSamplePartition.Validation };
        if (diverse) families = catalog.RootElement.GetProperty("CapturePartitions").EnumerateObject()
            .ToDictionary(f => f.Name, f => Enum.Parse<HarnessSamplePartition>(f.Value.GetString()!));
        using var generationEvidence = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(prior, "development-evidence.json"), ct));
        var configId = "live-submit-v1-" + Program.Hash(ByteHash(bytes) + ByteHash(await File.ReadAllBytesAsync(typeof(Program).Assembly.Location, ct)));
        var policy = new HarnessLiveCampaignPolicy(diverse ? "submission-2" : "submission-1", configId, version, candidate, families,
            [generationEvidence.RootElement.GetProperty("SourceHash").GetString()!]) {
            ActorModel = "mimo-v2.6-flash", ActorProtocol = "AnthropicMessages",
            Gates = new() { MinimumDevelopmentQualityGain = .05m, MaximumDurationRatio = 1.5m, MaximumTokenRatio = 1.25m, RequireCostMetrics = false } };
        string[] order = ["workspace-gates", "resource-base", "manifest-snapshot", "terminal-margin", "resource-base", "workspace-gates", "terminal-margin", "manifest-snapshot"];
        if (diverse) order = catalog.RootElement.GetProperty("AcquisitionOrder").EnumerateArray().Select(v => v.GetString()!).ToArray();
        await SaveAsync(dir, "plan.json", new { Schema = "live-submission-host.v1", Policy = policy, Order = order,
            MaximumAcquisitionTokens = 2_000_000, MaximumTotalTokens = 3_000_000, MaximumAttempts = order.Length,
            Seconds = 420, Requests = 12, MainOutput = 8192, SubmissionOnlyOutput = 256, Builds = 2, PublicChecks = 2,
            CatalogHash = ByteHash(bytes), Patch = patchResult, OriginalExtension = originalExtension, CandidateExtension = candidateExtension,
            Pairing = "Fresh same-configuration full repair sessions for frozen task identities; not checkpoint replay or replacement of collection outcomes.",
            Reserved = "Original two reserved catalog tasks only after development and frozen validation pass; one-use global claim before execution.",
            Stop = "Keep all original attempts. Unknown usage stops acquisition. No lowered cap, retries, source reassignment or synthetic failures." }, ct);
        var snapshot = Path.Combine(dir, "runner-source"); Directory.CreateDirectory(snapshot);
        await File.WriteAllBytesAsync(Path.Combine(snapshot, "catalog.json"), bytes, ct);
        foreach (var file in Directory.GetFiles(Path.Combine(repo.FullName, "spike", "Dougong.Evolution.Experiment"), "*.cs")) File.Copy(file, Path.Combine(snapshot, Path.GetFileName(file)));
        foreach (var file in new[] { typeof(Program).Assembly.Location, typeof(HarnessEvolutionEngine).Assembly.Location, typeof(LoopAgentRuntime).Assembly.Location, typeof(ChatClientFactory).Assembly.Location })
            File.Copy(file, Path.Combine(snapshot, Path.GetFileName(file)));
        if (!model) { Console.WriteLine("LIVE SUBMISSION CHECK: frozen contract, packages and patch verified; no provider calls"); return 0; }
        var error = ChatClientFactory.TryResolve(null, out var providers, out _);
        if (error is not null || providers is null || providers.Selected.Model != policy.ActorModel || providers.Selected.Protocol != ChatProtocol.AnthropicMessages)
            throw new InvalidDataException("Provider missing or actor configuration changed");
        return await ExecuteLiveSubmissionAsync(repo.FullName, dir, tasks, initial, version, candidate, candidateExtension, policy, patchResult, packages, order, store, true, ct);
    }

    // Read-only requalification consumes the original immutable observations; no acquisition replay.
    internal static async Task<int> ResumeLiveSubmissionAsync(CancellationToken ct, bool diverse = false, bool completeCollection = false)
    {
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "Dougong.slnx"))) repo = repo.Parent;
        if (repo is null) throw new IOException("Repository missing");
        var dir = Path.Combine(repo.FullName, "artifacts", "auto-harness-live", diverse ? "submission-batch-2" : "submission-batch-1");
        if (!File.Exists(Path.Combine(dir, "result.json"))) throw new InvalidDataException("Original acquisition has not finished; do not replace it");
        await using var claim = new FileStream(Path.Combine(dir, "resume.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        using var frozen = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dir, "plan.json"), ct));
        var policy = frozen.RootElement.GetProperty("Policy").Deserialize<HarnessLiveCampaignPolicy>(Program.Json)!;
        var patch = frozen.RootElement.GetProperty("Patch").Deserialize<SdkPatchValidationResult>(Program.Json)!;
        var candidateExtension = frozen.RootElement.GetProperty("CandidateExtension").Deserialize<HarnessExtensionReference>(Program.Json)!;
        var catalogRoot = Path.Combine(repo.FullName, "spike", "Dougong.Evolution.Experiment", diverse ? "corpus-live" : "corpus-next");
        var bytes = await File.ReadAllBytesAsync(Path.Combine(catalogRoot, "catalog.json"), ct);
        if (ByteHash(bytes) != frozen.RootElement.GetProperty("CatalogHash").GetString()) throw new InvalidDataException("Frozen catalog changed");
        using var catalog = JsonDocument.Parse(bytes);
        if (diverse) ValidateDiverseLiveCatalog(catalog.RootElement, ByteHash(bytes)); else ValidateExpandedCatalog(catalog.RootElement, ByteHash(bytes));
        var tasks = new Dictionary<string, CorpusTask>();
        foreach (var definition in catalog.RootElement.GetProperty("Tasks").EnumerateArray())
        { var task = await LoadCorpusTaskAsync(repo.FullName, catalogRoot, definition, ct, definition.GetProperty("Split").GetString()!); tasks.Add(task.Id, task); }
        var store = new HarnessBundleStore(Path.Combine(dir, "bundles"));
        var initial = await store.ReadAsync(policy.Original, ct);
        return await ExecuteLiveSubmissionAsync(repo.FullName, dir, tasks, initial, policy.Original, policy.Candidate,
            candidateExtension, policy, patch, Path.Combine(dir, "packages"), [], store, false, ct, completeCollection);
    }

    private static async Task<int> ExecuteLiveSubmissionAsync(string repo, string dir, IReadOnlyDictionary<string, CorpusTask> tasks,
        HarnessBundle initial, HarnessBundleVersion version, HarnessBundle candidate, HarnessExtensionReference candidateExtension,
        HarnessLiveCampaignPolicy policy, SdkPatchValidationResult patchResult, string packages, string[] order, HarnessBundleStore store, bool acquire, CancellationToken ct, bool completeCollection = false)
    {
        var reservedClaim = Path.Combine(repo, "artifacts", "evolution-sdk", "history", "reserved-expanded-validation.claim.json");
        if (acquire && File.Exists(reservedClaim)) throw new InvalidDataException("Original reserved dataset already consumed");
        var proofRoot = Path.Combine(dir, "proofs"); Directory.CreateDirectory(proofRoot);
        long total = 0; bool unknown = false;
        if (!acquire && File.Exists(Path.Combine(dir, "budget.json")))
        { using var budget = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dir, "budget.json"), ct));
            total = budget.RootElement.GetProperty("KnownTokens").GetInt64(); unknown = budget.RootElement.GetProperty("UnknownUsage").GetBoolean(); }
        async Task<HarnessTaskEvaluation> Account(IHarnessBundleEvaluator executor, HarnessEvaluationRequest request, CancellationToken token)
        {
            if (unknown || total >= 3_000_000) throw new InvalidOperationException("Shared live host budget exhausted or unknown");
            var result = await executor.EvaluateAsync(request, token);
            if (result.Metrics?.Usage.Tokens is { } tokens) total = checked(total + tokens); else unknown = true;
            await SaveAsync(dir, "budget.json", new { KnownTokens = total, UnknownUsage = unknown, Maximum = 3_000_000 }, CancellationToken.None);
            if (total > 3_000_000) throw new InvalidOperationException("Shared total token ceiling exceeded; no further execution or activation");
            return result;
        }
        async Task<HarnessLiveSample?> Lookup(HarnessLiveObservation observation, CancellationToken token)
        {
            var path = Path.Combine(proofRoot, observation.Id + ".json"); if (!File.Exists(path)) return null;
            var link = JsonSerializer.Deserialize<LiveTaskProof>(await File.ReadAllTextAsync(path, token), Program.Json)!;
            var rangePath = Path.Combine(link.TrialDirectory, "live-store-range.json");
            var resultPath = Path.Combine(link.TrialDirectory, "host-result.json");
            if (!File.Exists(rangePath) || !File.Exists(resultPath)) return null;
            using var range = JsonDocument.Parse(await File.ReadAllTextAsync(rangePath, token)); var r = range.RootElement;
            var stoppedPath = Path.Combine(link.TrialDirectory, "repair", "stopped-checkpoint.json");
            if (!File.Exists(stoppedPath) || !File.Exists(r.GetProperty("SourceTextPath").GetString()!)) return null;
            using var stopped = JsonDocument.Parse(await File.ReadAllTextAsync(stoppedPath, token));
            var c = stopped.RootElement.Deserialize<StoppedCheckpoint>(Program.Json)!;
            using var host = JsonDocument.Parse(await File.ReadAllTextAsync(resultPath, token));
            var evaluation = host.RootElement.GetProperty("Result").Deserialize<HarnessTaskEvaluation>(Program.Json)!;
            var usage = RawReportedTokens(Path.Combine(link.TrialDirectory, "repair"));
            var exact = LiveUsageMatches(observation, Path.Combine(link.TrialDirectory, "repair"), usage)
                && usage == evaluation.Metrics?.Usage.Tokens;
            await using var backing = await JsonlAgentStore.OpenAsync(r.GetProperty("StorePath").GetString()!, observation.SessionId, token);
            // Verification finishes before disposing the persistent store; return the verified sample below, not this handle.
            var evidence = new HarnessSubmissionStoreProof(backing, r.GetProperty("FirstSequence").GetInt64(), r.GetProperty("LastSequence").GetInt64(),
                await File.ReadAllTextAsync(r.GetProperty("SourceTextPath").GetString()!, token), link.Family, link.Partition,
                new(c.NativeCompleted, c.TerminalReason == "max_tokens", c.Submitted, c.SourceHash, c.RequestsUsed + c.ReviewCallsUsed,
                    c.MaximumRequests, 0, c.MaximumSeconds - c.ElapsedSeconds, 10), evaluation, exact);
            var sample = await new SubmissionStoreSampleVerifier((_, _) => Task.FromResult<HarnessSubmissionStoreProof?>(evidence)).VerifyAsync(observation, token);
            await SaveAsync(proofRoot, observation.Id + (acquire ? ".audit.json" : ".audit-v2.json"), new { VerifiedSubmissionStore = sample is not null,
                ExactProviderUsage = exact, ReportedTokens = usage, c.TerminalReason, c.NativeCompleted, c.Submitted,
                ObservationRequests = observation.ModelRequests.Count, Scope = "Verifier result; campaign independently applies eligibility and partition thresholds." }, token);
            return sample;
        }
        var verifier = new LiveHostVerifier(Lookup);
        var executor = new RealBundleEvaluator(Path.Combine(dir, "paired"), tasks, reservedClaim, failureHandoff: true, reliableHandoff: true, executablePackages: packages);
        var paired = new LiveHostEvaluator(async (request, token) => {
            var link = JsonSerializer.Deserialize<LiveTaskProof>(await File.ReadAllTextAsync(Path.Combine(proofRoot, request.Task.Id + ".json"), token), Program.Json)!;
            return await Account(executor, request with { Task = new(link.Family, tasks[link.Family].Contract) }, token);
        });
        var inner = new MeasuredLiveHarnessPipeline(store, policy, paired, async (result, token) => {
            if (!await AcceptLiveReservedAsync(dir, tasks, executor, Account, initial, version, candidate, result, policy.Gates, token)) return null;
            var journal = await store.ReadRunJournalAsync(result.RunId, token);
            return await new LocalHarnessChangeDelivery(Path.Combine(dir, "delivery")).DeliverAsync(new(policy.Id, candidate, result.Candidate!, candidateExtension,
                HarnessExtensionPackages.Resolve(packages, candidateExtension), patchResult, result) { EvaluationJournal = journal }, token);
        }, Path.Combine(dir, "pipeline"));
        var campaign = new HarnessLiveCampaign(Path.Combine(dir, "capture"), policy, verifier, new LiveHostPipeline(inner, dir));
        var acquisition = new RealBundleEvaluator(Path.Combine(dir, "acquisition"), tasks, reservedClaim, failureHandoff: true, reliableHandoff: true,
            executablePackages: packages, captureStoppedCheckpoints: true, liveCapture: trial => new HarnessLiveCapture(new LiveHostSink(campaign, async (observation, token) => {
                using var request = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(trial, "request.json"), token));
                var family = request.RootElement.GetProperty("TaskId").GetString()!;
                await SaveAsync(proofRoot, observation.Id + ".json", new LiveTaskProof(trial, family, policy.Families[family]), token);
            }), policy.ConfigurationId, TimeSpan.Zero));
        int acquisitionCount = 0;
        if (!acquire) { using var history = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dir, "acquisition-results.json"), ct)); acquisitionCount = history.RootElement.GetArrayLength(); }
        var acquisitions = new List<object>(); HarnessLivePipelineResult stage = await campaign.PrepareAsync(ct);
        foreach (var family in acquire ? order : Array.Empty<string>())
        {
            if (unknown || total >= 2_000_000 || stage.Stage != "WaitingForIndependentSamples") break;
            var trial = Guid.NewGuid().ToString("N");
            await SaveAsync(dir, "progress.json", new { Started = acquisitions.Count + 1, Trial = trial, Task = family }, ct);
            var result = await Account(acquisition, new("live-acquisition-1", trial, new(family, tasks[family].Contract), version, initial), ct);
            acquisitions.Add(new { Task = family, Trial = trial, Result = result });
            await SaveAsync(dir, "acquisition-results.json", acquisitions, CancellationToken.None);
            // Host owns the worker: qualification sees both final observation AND completed independent acceptance.
            stage = unknown ? await campaign.PrepareAsync(ct) : await campaign.AdvanceAsync(ct);
            await SaveAsync(dir, "campaign-progress.json", stage, CancellationToken.None);
        }
        if (!acquire && !unknown) stage = await campaign.AdvanceAsync(ct);
        if (acquire || completeCollection)
            stage = await campaign.CompleteCollectionAsync("Predeclared finite acquisition ended; target-specific failure evidence did not unlock the unchanged gates", ct);
        await SaveAsync(dir, acquire ? "result.json" : completeCollection ? "closure-result.json" : "resume-result.json", new { Stage = stage, Attempts = acquire ? acquisitions.Count : acquisitionCount, AcquisitionReplayed = false, KnownTokens = total, UnknownUsage = unknown,
            ReservedUsed = File.Exists(reservedClaim), Active = await store.GetActiveAsync(initial.Name, ct), BackgroundPaidProcessRunning = false }, CancellationToken.None);
        Console.WriteLine("LIVE SUBMISSION RESULT: " + stage.Stage + "; attempts=" + (acquire ? acquisitions.Count : acquisitionCount) + "; tokens=" + total);
        return 0;
    }

    private static bool LiveUsageMatches(HarnessLiveObservation observation, string directory, long? total)
    {
        var traces = Directory.GetFiles(directory, "transport-*.json");
        if (total is null || traces.Length != observation.ModelRequests.Count || observation.ModelRequests.Count == 0
            || observation.ModelRequests.Any(m => m.InputTokens is null or < 0 || m.OutputTokens is null or < 0)) return false;
        foreach (var trace in traces)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(trace));
            var snapshots = doc.RootElement.GetProperty("UsageSnapshots").EnumerateArray().ToArray();
            // message_start output=0 is provisional; it cannot stand in for final output usage.
            if (snapshots.Length < 2 || !snapshots[^1].TryGetProperty("output_tokens", out var output) || output.GetInt64() < 0) return false;
        }
        return observation.ModelRequests.Sum(m => m.InputTokens + m.OutputTokens + (m.CacheReadTokens ?? 0) + (m.CacheCreationTokens ?? 0)) == total;
    }

    internal static Check[] CheckLiveSubmissionHost(string root)
    {
        var directory = Path.Combine(root, "live-usage-contract"); Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "transport-01.json");
        File.WriteAllText(path, """{"HttpStatus":200,"HasTerminalSignal":true,"UsageSnapshots":[{"input_tokens":3,"output_tokens":0},{"output_tokens":9}]}""");
        var observation = new HarnessLiveObservation("sample", "session", "repair", "config", null, false, false, 100,
            [new(1, "tool_calls", true, 3, 9, null, "hash", 10)]);
        var checks = new List<Check> {
            new("live-exact-component-usage-does-not-require-provider-total", LiveUsageMatches(observation, directory, RawReportedTokens(directory)), "Reported input/output reconcile; absent optional total remains null"),
            new("live-missing-output-remains-unknown", !LiveUsageMatches(observation with { ModelRequests = [observation.ModelRequests[0] with { OutputTokens = null }] }, directory, 12), "No cap-based inference") };
        File.WriteAllText(path, """{"HttpStatus":200,"HasTerminalSignal":true,"UsageSnapshots":[{"input_tokens":3,"output_tokens":0}]}""");
        checks.Add(new("live-provisional-zero-is-not-terminal-usage", !LiveUsageMatches(observation, directory, 12), "Start snapshot alone cannot qualify"));
        HarnessTaskEvaluation Evaluation(bool task, bool protectedCheck = true, long tokens = 100) => new(true, task,
            [new("task", task, "fixture"), new("preserved", protectedCheck, "fixture")], new(task ? 1 : 0, 100, new(tokens, null, "PLAN")), "mechanism check", "fixture");
        var old = new[] { Evaluation(false), Evaluation(true) }; var better = new[] { Evaluation(true), Evaluation(true) };
        var gates = new HarnessPromotionPolicy { RequireCostMetrics = false, MaximumDurationRatio = 1.5m, MaximumTokenRatio = 1.25m };
        checks.Add(new("live-reserved-accepts-measured-quality-within-original-budgets", LiveReservedGate(old, better, gates), "Holdout requires no per-task regression"));
        checks.Add(new("live-reserved-rejects-check-regression", !LiveReservedGate(old, [Evaluation(true, false), Evaluation(true)], gates), "Aggregate improvement cannot hide a protected failure"));
        checks.Add(new("live-reserved-rejects-token-regression", !LiveReservedGate(old, [Evaluation(true, tokens: 200), Evaluation(true)], gates), "Original token ratio remains 1.25"));
        checks.Add(new("live-reserved-rejects-incomplete-evidence", !LiveReservedGate(old, [better[0] with { Completed = false }, better[1]], gates), "Incomplete execution cannot authorize delivery"));
        return checks.ToArray();
    }

    private sealed class LiveHostVerifier(Func<HarnessLiveObservation, CancellationToken, Task<HarnessLiveSample?>> verify) : IHarnessLiveSampleVerifier
    { public Task<HarnessLiveSample?> VerifyAsync(HarnessLiveObservation observation, CancellationToken ct) => verify(observation, ct); }
    private sealed class LiveHostEvaluator(Func<HarnessEvaluationRequest, CancellationToken, Task<HarnessTaskEvaluation>> evaluate) : IHarnessBundleEvaluator
    { public Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest request, CancellationToken ct) => evaluate(request, ct); }
    private sealed class LiveHostSink(HarnessLiveCampaign campaign, Func<HarnessLiveObservation, CancellationToken, Task> link) : IHarnessLiveCheckpointSink
    {
        public Task CheckpointAsync(HarnessLiveObservation observation, CancellationToken ct) => campaign.CheckpointAsync(observation, ct);
        public async Task RecordAsync(HarnessLiveObservation observation, CancellationToken ct) { await link(observation, ct); await campaign.RecordAsync(observation, ct); }
    }
    private sealed class LiveHostPipeline(IHarnessLiveEvaluationPipeline inner, string directory) : IHarnessLiveEvaluationPipeline
    {
        public async Task<HarnessLivePipelineResult> RunAsync(HarnessFrozenLiveSet samples, CancellationToken ct)
        {
            var result = await inner.RunAsync(samples, ct);
            var path = Path.Combine(directory, "reserved-result.json");
            if (File.Exists(path)) { using var report = JsonDocument.Parse(await File.ReadAllTextAsync(path, ct));
                if (!report.RootElement.GetProperty("Passed").GetBoolean()) return result with { Stage = "ReservedRejected", Reason = "Original reserved quality/resource gate rejected; no delivery or activation." }; }
            if (File.Exists(Path.Combine(directory, "reserved.started")) && !File.Exists(path))
                return result with { Stage = "ReservedInterrupted", Reason = "Original reserved attempt incomplete; retained without replacement or activation." };
            return result;
        }
    }

    private static async Task<bool> AcceptLiveReservedAsync(string directory, IReadOnlyDictionary<string, CorpusTask> tasks, IHarnessBundleEvaluator executor,
        Func<IHarnessBundleEvaluator, HarnessEvaluationRequest, CancellationToken, Task<HarnessTaskEvaluation>> account,
        HarnessBundle original, HarnessBundleVersion originalVersion, HarnessBundle candidate, HarnessEvolutionResult accepted, HarnessPromotionPolicy gates, CancellationToken ct)
    {
        var path = Path.Combine(directory, "reserved-result.json");
        if (File.Exists(path)) { using var result = JsonDocument.Parse(await File.ReadAllTextAsync(path, ct)); return result.RootElement.GetProperty("Passed").GetBoolean(); }
        var claim = Path.Combine(directory, "reserved.started");
        if (File.Exists(claim)) return false; // Interrupted reserved tasks are never replaced.
        await File.WriteAllTextAsync(claim, accepted.RunId, ct);
        var old = new List<HarnessTaskEvaluation>(); var next = new List<HarnessTaskEvaluation>(); int n = 0;
        foreach (var task in tasks.Values.Where(t => t.Definition.GetProperty("Split").GetString() == "validation"))
        {
            foreach (var newer in ++n % 2 == 1 ? new[] { false, true } : new[] { true, false })
            {
                var evaluation = await account(executor, new(accepted.RunId, Guid.NewGuid().ToString("N"), new(task.Id, task.Contract),
                    newer ? accepted.Candidate! : originalVersion, newer ? candidate : original), ct);
                (newer ? next : old).Add(evaluation);
            }
        }
        var pass = LiveReservedGate(old, next, gates);
        await SaveAsync(directory, "reserved-result.json", new { Passed = pass, Original = old, Candidate = next, Gates = gates, NoReplay = true }, CancellationToken.None);
        return pass;
    }

    private static bool LiveReservedGate(IReadOnlyList<HarnessTaskEvaluation> old, IReadOnlyList<HarnessTaskEvaluation> next, HarnessPromotionPolicy gates)
    {
        if (old.Count != 2 || next.Count != 2 || old.Concat(next).Any(r => !r.Completed || r.Metrics?.Usage.Tokens is null || r.Metrics.Usage.Currency != "PLAN")) return false;
        for (int i = 0; i < old.Count; i++)
        {
            if (old[i].Passed && !next[i].Passed || next[i].Metrics!.Quality < old[i].Metrics!.Quality) return false;
            var checks = next[i].Checks.ToDictionary(c => c.Name, StringComparer.Ordinal);
            if (old[i].Checks.Any(c => !checks.TryGetValue(c.Name, out var check) || c.Passed && !check.Passed)) return false;
        }
        return next.Sum(r => r.Metrics!.Quality) >= old.Sum(r => r.Metrics!.Quality)
            && next.Sum(r => r.Metrics!.ElapsedSeconds) <= old.Sum(r => r.Metrics!.ElapsedSeconds) * gates.MaximumDurationRatio
            && next.Sum(r => r.Metrics!.Usage.Tokens!.Value) <= old.Sum(r => r.Metrics!.Usage.Tokens!.Value) * gates.MaximumTokenRatio;
    }
}
