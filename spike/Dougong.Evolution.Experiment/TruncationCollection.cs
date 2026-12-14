using System.Diagnostics;
using System.Text.Json;
using Dougong.Agent;
using Dougong.Ai;
using Dougong.Evolution;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private sealed record StoppedCheckpoint(string Target, string SourceHash, string? TerminalReason, bool NativeCompleted,
        bool Submitted, int RequestsUsed, int ReviewCallsUsed, int MaximumRequests, decimal ElapsedSeconds,
        decimal MaximumSeconds, long? Tokens, string SourceFile, string? TransportFile);

    private static async Task CaptureStoppedCheckpointAsync(RepairState state, SubmissionDecision? decision, List<AgentEvent> events, string log)
    {
        var path = Path.Combine(log, "stopped-checkpoint.json");
        if (File.Exists(path)) throw new InvalidDataException("Stopped checkpoint already frozen");
        var text = await File.ReadAllTextAsync(Path.Combine(state.Work, state.TargetFile));
        var captured = Path.Combine(log, "stopped-source.cs"); await File.WriteAllTextAsync(captured, text);
        var terminal = Directory.GetFiles(log, "transport-*.json").Order(StringComparer.Ordinal).LastOrDefault(); string? reason = null;
        if (terminal is not null)
        {
            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(terminal));
            if (json.RootElement.TryGetProperty("StopReason", out var value) && value.ValueKind == JsonValueKind.String) reason = value.GetString();
        }
        var checkpoint = new StoppedCheckpoint(state.TargetFile, Program.Hash(text), reason,
            events.OfType<AgentEvent.RunFinished>().LastOrDefault()?.Outcome == AgentRunOutcome.Completed,
            decision?.Accepted == true, state.CurrentRequest, state.ContractReviewCalls, 12,
            (decimal)(state.RepairClock?.Elapsed.TotalSeconds ?? state.RepairSeconds), state.RepairSeconds, RawReportedTokens(log), captured, terminal);
        await SaveAsync(log, "stopped-checkpoint.json", checkpoint, CancellationToken.None);
    }

    internal static async Task<int> CollectTruncationSamplesAsync(CancellationToken ct)
    {
        var repo = new DirectoryInfo(AppContext.BaseDirectory); while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "Dougong.slnx"))) repo = repo.Parent;
        if (repo is null) throw new IOException("Repository missing");
        var error = ChatClientFactory.TryResolve(null, out var providers, out _);
        if (error is not null || providers is null) throw new ArgumentException("Provider missing");
        if (providers.Selected.Model != "mimo-v2.6-flash" || providers.Selected.Protocol != ChatProtocol.AnthropicMessages)
            throw new InvalidDataException("Frozen actor configuration changed");
        var directory = Path.Combine(repo.FullName, "artifacts", "auto-harness-executable", "sample-collection-1"); Directory.CreateDirectory(directory);
        await using var lease = new FileStream(Path.Combine(directory, "run.claim"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        Console.WriteLine("TRUNCATION COLLECTION: " + directory);
        var oldProof = Path.Combine(repo.FullName, "artifacts", "auto-harness-executable", "recovery-proof-2");
        using var proof = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(oldProof, "result.json"), ct));
        var original = proof.RootElement.GetProperty("OriginalPackage").Deserialize<HarnessExtensionReference>(Program.Json)!;
        var candidate = proof.RootElement.GetProperty("CandidatePackage").Deserialize<HarnessExtensionReference>(Program.Json)!;
        var packages = Path.Combine(directory, "packages"); Directory.CreateDirectory(packages);
        foreach (var reference in new[] { original, candidate })
        {
            File.Copy(HarnessExtensionPackages.Resolve(Path.Combine(oldProof, "packages"), reference), HarnessExtensionPackages.Resolve(packages, reference));
            await HarnessExtensionPackages.VerifyAsync(packages, reference, ct);
        }
        var catalogRoot = Path.Combine(repo.FullName, "spike", "Dougong.Evolution.Experiment", "corpus-next");
        var bytes = await File.ReadAllBytesAsync(Path.Combine(catalogRoot, "catalog.json"), ct); using var catalog = JsonDocument.Parse(bytes);
        ValidateExpandedCatalog(catalog.RootElement, ByteHash(bytes));
        var tasks = new Dictionary<string, CorpusTask>();
        foreach (var definition in catalog.RootElement.GetProperty("Tasks").EnumerateArray().Where(t => t.GetProperty("Split").GetString() == "development"))
        {
            var task = await LoadCorpusTaskAsync(repo.FullName, catalogRoot, definition, ct, "development"); tasks.Add(task.Id, task);
        }
        string[] order = ["workspace-gates", "resource-base", "manifest-snapshot", "terminal-margin", "resource-base", "workspace-gates", "terminal-margin", "manifest-snapshot"];
        var initial = new HarnessBundle("repository-repair", [
            new(HarnessAssetKind.SystemPrompt, "method", "Read the task and affected source. Trace the input to the incorrect behavior. Make a minimal general repair, preserve public contracts and resource bounds, and run the public examples. Use their actual results to correct failures before finishing. Do not infer behavioral success from compilation alone."),
            new(HarnessAssetKind.ContextPolicy, "context", JsonSerializer.Serialize(new HarnessContextPolicy(128000, 8192))),
            new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy(HarnessRepairTools))),
            new(HarnessAssetKind.CompletionCheck, "completion", JsonSerializer.Serialize(new HarnessCompletionPolicy(["compiled", "task"]))),
            new(HarnessAssetKind.ExecutionExtension, "execution", JsonSerializer.Serialize(original, new JsonSerializerOptions(JsonSerializerDefaults.Web)))
        ]);
        var snapshot = Path.Combine(directory, "runner-source"); Directory.CreateDirectory(snapshot);
        foreach (var file in Directory.GetFiles(Path.Combine(repo.FullName, "spike", "Dougong.Evolution.Experiment"), "*.cs")) File.Copy(file, Path.Combine(snapshot, Path.GetFileName(file)));
        foreach (var file in new[] { typeof(Program).Assembly.Location, typeof(HarnessEvolutionEngine).Assembly.Location, typeof(LoopAgentRuntime).Assembly.Location, typeof(ChatClientFactory).Assembly.Location })
            File.Copy(file, Path.Combine(snapshot, Path.GetFileName(file)));
        var plan = new
        {
            Schema = "real-truncation-acquisition.v1", Original = original, Candidate = candidate, InitialBundle = initial,
            CatalogHash = ByteHash(bytes), AcquisitionOrder = order, Attempts = 8, MaximumCollectionTokens = 2_000_000, MaximumTotalNewTokens = 3_000_000,
            MaximumSeconds = 420, MaximumRequests = 12, MaximumOutputTokens = 8192, Builds = 2, PublicChecks = 2,
            Gates = new HarnessPromotionPolicy { MinimumDevelopmentQualityGain = .05m, MaximumDurationRatio = 1.5m, MaximumTokenRatio = 1.25m, RequireCostMetrics = false },
            Selection = "Keep all8 predeclared attempts. Development families=workspace-gates/resource-base; frozen validation families=manifest-snapshot/terminal-margin. Require at least one distinct eligible truncated failure and one normal passing protection in each split. No same source/text signature across splits; prior candidate-generation source or response hashes excluded from independent failures. Candidate frozen before acquisition, no generator calls or use of validation in generation.",
            Eligibility = "Actual final max_tokens plus native Completed and missing committed receipt; exact stopped source bytes; precise usage; remaining original requests and >=10seconds. Intermediate truncations later submitted are recovered protections, not failed task outcomes. Synthetic fixtures and v6 training replay excluded. Unknown transport usage remains ineligible. No reduced output cap or budget to induce failures.",
            Scope = "Fresh sessions of existing historical development tasks; not new repair-task families or original reserved acceptance data. Original reserved dataset remains untouched until development and frozen checkpoint validation gates pass."
        };
        await SaveAsync(directory, "plan.json", plan, ct);
        var store = new HarnessBundleStore(Path.Combine(directory, "bundles")); var version = await store.ImportAsync(initial, ct);
        await store.ActivateAsync(version, 0, "Isolated collection original only", ct);
        var reservation = Path.Combine(repo.FullName, "artifacts", "evolution-sdk", "history", "reserved-expanded-validation.claim.json");
        var evaluator = new RealBundleEvaluator(directory, tasks, reservation, failureHandoff: true, reliableHandoff: true,
            executablePackages: packages, captureStoppedCheckpoints: true);
        var results = new List<object>(); long known = 0; var clock = Stopwatch.StartNew();
        foreach (var (taskId, i) in order.Select((id, i) => (id, i)))
        {
            ct.ThrowIfCancellationRequested(); if (known >= 2_000_000 || clock.Elapsed > TimeSpan.FromMinutes(55)) break;
            var trial = Guid.NewGuid().ToString("N");
            await SaveAsync(directory, "progress.json", new { Started = i + 1, Completed = results.Count, KnownTokens = known, trial, taskId }, ct);
            var result = await evaluator.EvaluateAsync(new("collection-1", trial, new(taskId, tasks[taskId].Contract), version, initial), ct);
            results.Add(new { Index = i, Task = taskId, Trial = trial, Result = result });
            if (result.Metrics?.Usage.Tokens is { } tokens) known += tokens;
            await SaveAsync(directory, "acquisition-results.json", results, CancellationToken.None);
            if (result.Metrics?.Usage.Tokens is null) break;
        }
        await SaveAsync(directory, "collection-result.json", new { Attempts = results.Count, KnownTokens = known, CompleteSchedule = results.Count == order.Length,
            ElapsedSeconds = clock.Elapsed.TotalSeconds, Promoted = false, CandidateEvaluated = false, ReservedUsed = false,
            Next = "Audit and freeze sample manifest before any candidate evaluation; stop if either split lacks independent failures/protections." }, CancellationToken.None);
        Console.WriteLine("COLLECTION FINISHED: attempts=" + results.Count + "; tokens=" + known + "; " + directory);
        return 0;
    }
}
