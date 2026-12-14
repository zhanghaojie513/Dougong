using System.Diagnostics;
using System.Text.Json;
using Dougong.Agent;
using Dougong.Ai;
using Dougong.Evolution;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private const string ExtensionSeed = """
        using System.Text.Json;
        internal static class Policy
        {
            // Defect: a completed, truncated response without a submitted receipt is always abandoned.
            // This worker may only request a submission continuation, never create a receipt or edit source.
            // JSON facts: nativeCompleted,truncated,submitted,sourceHash,requestsUsed,maximumRequests,
            // continuationAttempts,remainingSeconds,requiredReserveSeconds. All budget facts are host-owned.
            internal static bool Continue(JsonElement facts)
            {
                return false;
            }
        }
        """;
    private const string ExtensionWorker = """"
        using System.Text.Json;
        if (args.Length != 0)
        {
            using var facts = JsonDocument.Parse("""{"nativeCompleted":true,"truncated":true,"submitted":false,"sourceHash":"fixture","requestsUsed":3,"maximumRequests":12,"continuationAttempts":0,"remainingSeconds":100,"requiredReserveSeconds":10}""");
            return Policy.Continue(facts.RootElement) ? 0 : 1;
        }
        using var input = JsonDocument.Parse(Console.ReadLine()!);
        Console.WriteLine(JsonSerializer.Serialize(new { continueSubmission = Policy.Continue(input.RootElement) }));
        return 0;
        """";

    private static async Task<string> IsolatedGitAsync(string directory, CancellationToken ct, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(ct); var stderr = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct); var text = await stdout; await stderr;
        if (process.ExitCode != 0) throw new InvalidDataException("Isolated source snapshot Git operation failed"); return text.Trim();
    }
    internal static async Task<int> RunExecutableCampaignAsync(bool model, CancellationToken ct)
    {
        var repo = new DirectoryInfo(AppContext.BaseDirectory); while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "Dougong.slnx"))) repo = repo.Parent;
        if (repo is null) throw new IOException("Repository missing");
        var batch = Path.Combine(repo.FullName, "artifacts", "auto-harness-executable", "batch-1"); Directory.CreateDirectory(batch);
        // A run is append-only. No replay can replace the frozen batch's original results.
        var claim = Path.Combine(batch, model ? "run.claim" : "check-" + Guid.NewGuid().ToString("N"));
        await using var lease = new FileStream(claim, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var dir = Path.Combine(batch, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + (model ? "-run" : "-check")); Directory.CreateDirectory(dir);
        Console.WriteLine("EXECUTABLE CAMPAIGN: " + dir);
        var source = Path.Combine(dir, "source"); Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "Policy.cs"), ExtensionSeed + "\n", ct);
        await File.WriteAllTextAsync(Path.Combine(source, "Program.cs"), ExtensionWorker, ct);
        await File.WriteAllTextAsync(Path.Combine(source, "HarnessWorker.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><NuGetAudit>false</NuGetAudit><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup></Project>", ct);
        await File.WriteAllTextAsync(Path.Combine(source, ".gitignore"), "bin/\nobj/\n", ct);
        await IsolatedGitAsync(source, ct, "init", "-q"); await IsolatedGitAsync(source, ct, "add", ".");
        await IsolatedGitAsync(source, ct, "-c", "user.name=Harness Snapshot", "-c", "user.email=harness@example.invalid", "-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "commit", "-qm", "Freeze executable harness baseline");
        var commit = await IsolatedGitAsync(source, ct, "rev-parse", "HEAD");
        var built = await Execution.ProcessAsync(source, ["build", "HarnessWorker.csproj", "-c", "Release", "--nologo", "-v", "quiet"], 60, ct);
        await SaveAsync(dir, "baseline-build.json", built, ct);
        if (built.ExitCode != 0) throw new InvalidDataException("Frozen extension baseline failed to build");
        var packageRoot = Path.Combine(dir, "campaigns", "packages");
        string[] artifacts = ["HarnessWorker.dll", "HarnessWorker.deps.json", "HarnessWorker.runtimeconfig.json"];
        var originalPackage = await HarnessExtensionPackages.CreateAsync(Path.Combine(source, "bin", "Release", "net11.0"), artifacts[0], artifacts, packageRoot, ct);
        var catalogRoot = Path.Combine(repo.FullName, "spike", "Dougong.Evolution.Experiment", "corpus-next");
        var bytes = await File.ReadAllBytesAsync(Path.Combine(catalogRoot, "catalog.json"), ct); using var catalog = JsonDocument.Parse(bytes);
        ValidateExpandedCatalog(catalog.RootElement, ByteHash(bytes));
        var tasks = new Dictionary<string, CorpusTask>();
        foreach (var definition in catalog.RootElement.GetProperty("Tasks").EnumerateArray())
        {
            var task = await LoadCorpusTaskAsync(repo.FullName, catalogRoot, definition, ct, definition.GetProperty("Split").GetString()!); tasks.Add(task.Id, task);
        }
        HarnessEvaluationTask[] Split(string split) => tasks.Values.Where(t => t.Definition.GetProperty("Split").GetString() == split).Select(t => new HarnessEvaluationTask(t.Id, t.Contract)).ToArray();
        var initial = new HarnessBundle("repository-repair", [
            new(HarnessAssetKind.SystemPrompt, "method", "Read the task and affected source. Trace the input to the incorrect behavior. Make a minimal general repair, preserve public contracts and resource bounds, and run the public examples. Use their actual results to correct failures before finishing. Do not infer behavioral success from compilation alone."),
            new(HarnessAssetKind.ContextPolicy, "context", JsonSerializer.Serialize(new HarnessContextPolicy(128000, 8192))),
            new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy(HarnessRepairTools))),
            new(HarnessAssetKind.CompletionCheck, "completion", JsonSerializer.Serialize(new HarnessCompletionPolicy(["compiled", "task"]))),
            new(HarnessAssetKind.ExecutionExtension, "execution", JsonSerializer.Serialize(originalPackage, new JsonSerializerOptions(JsonSerializerDefaults.Web)))
        ]);
        var plan = new ExecutableHarnessCampaignPlan("executable-batch-1", new(source, commit, ["Policy.cs"], [
            new("build", "dotnet", ["build", "HarnessWorker.csproj", "-c", "Release", "--nologo", "-v", "quiet"]),
            new("regression", "dotnet", ["run", "--project", "HarnessWorker.csproj", "-c", "Release", "--no-build", "--", "check"], BaselineExpectedExitCode: 1)
        ]), new(initial.Name, SdkHistorySet, "real-executable-harness.v1", Split("development"), Split("validation"))
        {
            MaximumRounds = 1, Repeats = 1, MaximumTaskExecutions = 12, MaximumCampaignTokens = 2_995_000,
            MaximumCampaignCost = null, Currency = "PLAN", Timeout = TimeSpan.FromMinutes(58),
            Gates = new() { MinimumDevelopmentQualityGain = .05m, MaximumDurationRatio = 1.5m, MaximumTokenRatio = 1.25m, RequireCostMetrics = false }
        }, "bin/Release/net11.0", artifacts[0], artifacts);
        var snapshot = Path.Combine(dir, "runner-source"); Directory.CreateDirectory(snapshot);
        foreach (var file in Directory.GetFiles(Path.Combine(repo.FullName, "spike", "Dougong.Evolution.Experiment"), "*.cs")) File.Copy(file, Path.Combine(snapshot, Path.GetFileName(file)));
        foreach (var file in Directory.GetFiles(Path.Combine(repo.FullName, "src", "Dougong.Evolution"), "*.cs")) File.Copy(file, Path.Combine(snapshot, "sdk-" + Path.GetFileName(file)));
        await File.WriteAllBytesAsync(Path.Combine(snapshot, "catalog.json"), bytes, ct);
        foreach (var file in new[] { typeof(Program).Assembly.Location, typeof(HarnessEvolutionEngine).Assembly.Location, typeof(LoopAgentRuntime).Assembly.Location, typeof(ChatClientFactory).Assembly.Location })
            File.Copy(file, Path.Combine(snapshot, Path.GetFileName(file)));
        await SaveAsync(dir, "frozen.json", new { Plan = plan, Initial = initial, CatalogHash = ByteHash(bytes), ActorModel = "mimo-v2.6-flash", OptimizerModel = "mimo-v2.6-pro",
            Scope = "Generated executable code, pinned source patch, genuine historical repair tasks, unchanged compiled/task and all per-check gates. Live v6 submission replay is separate integration evidence, never task success or held-out data.",
            Budget = "3m tokens total: engine2995000 + separate live replay5000; one round12 task executions; 420s/12 requests/build2/public2 each. Gates quality+.05,duration1.5,tokens1.25; monetary price unknown as before.",
            RunnerHash = ByteHash(await File.ReadAllBytesAsync(typeof(Program).Assembly.Location, ct)), SdkHash = ByteHash(await File.ReadAllBytesAsync(typeof(HarnessEvolutionEngine).Assembly.Location, ct)) }, ct);
        if (!model) { Console.WriteLine("EXECUTABLE CHECK: baseline package built and verified; frozen protocol written; no provider calls"); return 0; }
        var error = ChatClientFactory.TryResolve(null, out var providers, out _);
        if (error is not null || providers is null) throw new ArgumentException("Provider missing");
        var config = providers.Selected;
        if (config.Model != "mimo-v2.6-flash" || config.Protocol != ChatProtocol.AnthropicMessages) throw new InvalidDataException("Frozen actor configuration changed");
        var reservation = Path.Combine(repo.FullName, "artifacts", "evolution-sdk", "history", "reserved-expanded-validation.claim.json");
        if (File.Exists(reservation)) throw new InvalidDataException("Reserved dataset already consumed");
        var store = new HarnessBundleStore(Path.Combine(dir, "bundles")); var original = await store.ImportAsync(initial, ct); await store.ActivateAsync(original, 0, "Isolated original executable harness", ct);
        var generation = Path.Combine(dir, "generation"); Directory.CreateDirectory(generation);
        using var http = new HttpClient(new TransportTraceHandler(generation, new SocketsHttpHandler(), "disabled")) { Timeout = TimeSpan.FromSeconds(120) };
        using var client = ChatClientFactory.Create(config with { Model = "mimo-v2.6-pro" }, http);
        var planner = new ExactExecutablePlanner(new ChatExecutableHarnessPatchPlanner(client, _ => null, "PLAN"), generation);
        var evaluator = new RealBundleEvaluator(dir, tasks, reservation, failureHandoff: true, reliableHandoff: true, executablePackages: packageRoot);
        var campaign = new ExecutableHarnessCampaign(Path.Combine(dir, "campaigns"), store, planner, evaluator, new LocalHarnessChangeDelivery(Path.Combine(dir, "deliveries")));
        var result = await campaign.RunAsync(plan, ct);
        await SaveAsync(dir, "result.json", result, CancellationToken.None);
        var candidateFile = Path.Combine(dir, "campaigns", plan.Id, "candidates.json");
        if (File.Exists(candidateFile))
        {
            using var candidates = JsonDocument.Parse(await File.ReadAllTextAsync(candidateFile, ct));
            var reference = JsonSerializer.Deserialize<HarnessExtensionReference>(candidates.RootElement[0].GetProperty("extension").GetRawText(), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            try
            {
                var tokens = await RunLiveHandoffReplayAsync(repo.FullName, dir, config, ct, HarnessExtensionPackages.OpenLocalProcess(packageRoot, reference));
                await SaveAsync(dir, "integration.json", new { Passed = tokens <= 5000, Tokens = tokens, Limit = 5000, Scope = "Historical truncated output plus new live model continuation; not repair quality or held-out acceptance." }, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { await SaveAsync(dir, "integration.json", new { Passed = false, Type = ex.GetType().Name }, CancellationToken.None); }
        }
        Console.WriteLine("EXECUTABLE RESULT: " + result.Stage + "; " + result.Evaluation?.Outcome + "; evidence=" + dir);
        return result.Stage == "Delivered" ? 0 : 1;
    }
    private sealed class ExactExecutablePlanner(IExecutableHarnessPatchPlanner inner, string directory) : IExecutableHarnessPatchPlanner
    {
        public async Task<ExecutableHarnessPatchProposal> ProposeAsync(ExecutableHarnessPatchRequest request, CancellationToken ct)
        {
            await SaveAsync(directory, "request.json", request, ct);
            var result = await inner.ProposeAsync(request, ct);
            await SaveAsync(directory, "response.json", result, CancellationToken.None);
            return result with { Usage = new(RawReportedTokens(directory), null, "PLAN") };
        }
    }
}
