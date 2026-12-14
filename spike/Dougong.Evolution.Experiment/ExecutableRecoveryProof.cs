using System.Text.Json;
using Dougong.Agent;
using Dougong.Ai;
using Dougong.Evolution;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    internal static async Task<int> RunExecutableRecoveryProofAsync(CancellationToken ct, int revision = 1)
    {
        var repo = new DirectoryInfo(AppContext.BaseDirectory); while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "Dougong.slnx"))) repo = repo.Parent;
        if (repo is null) throw new IOException("Repository missing");
        var error = ChatClientFactory.TryResolve(null, out var providers, out _);
        if (error is not null || providers is null) throw new ArgumentException("Provider missing");
        var config = providers.Selected;
        if (config.Model != "mimo-v2.6-flash" || config.Protocol != ChatProtocol.AnthropicMessages) throw new InvalidDataException("Frozen actor configuration changed");
        var dir = Path.Combine(repo.FullName, "artifacts", "auto-harness-executable", "recovery-proof-" + revision); Directory.CreateDirectory(dir);
        await using var claim = new FileStream(Path.Combine(dir, "run.claim"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        Console.WriteLine("EXECUTABLE RECOVERY PROOF: " + dir);
        var source = Path.Combine(dir, "source"); Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "Policy.cs"), ExtensionSeed + "\n", ct);
        await File.WriteAllTextAsync(Path.Combine(source, "Program.cs"), ExtensionWorker, ct);
        await File.WriteAllTextAsync(Path.Combine(source, "HarnessWorker.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><NuGetAudit>false</NuGetAudit><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup></Project>", ct);
        await File.WriteAllTextAsync(Path.Combine(source, ".gitignore"), "bin/\nobj/\n", ct);
        await IsolatedGitAsync(source, ct, "init", "-q"); await IsolatedGitAsync(source, ct, "add", ".");
        await IsolatedGitAsync(source, ct, "-c", "user.name=Harness Snapshot", "-c", "user.email=harness@example.invalid", "-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "commit", "-qm", "Freeze truncated-output recovery baseline");
        var commit = await IsolatedGitAsync(source, ct, "rev-parse", "HEAD");
        var archived = Path.Combine(repo.FullName, "artifacts", "auto-harness-real", "batch-v6", "20261210-075945-run-e03c52ec", "trials", "817361e1a4f641c1b29941eb81a3fe24");
        using var submission = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(archived, "submission.json"), ct));
        using var terminal = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(archived, "repair", "transport-03.json"), ct));
        using var taskRequest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(archived, "request.json"), ct));
        var prior = submission.RootElement;
        if (prior.GetProperty("SubmissionDecision").ValueKind != JsonValueKind.Null || terminal.RootElement.GetProperty("StopReason").GetString() != "max_tokens"
            || !terminal.RootElement.GetProperty("HasTerminalSignal").GetBoolean()) throw new InvalidDataException("Archived development failure changed");
        var originalElapsed = prior.GetProperty("ElapsedSeconds").GetDecimal();
        var originalCalls = Directory.GetFiles(Path.Combine(archived, "repair"), "request-*.json").Length;
        var originalTokens = RawReportedTokens(Path.Combine(archived, "repair")) ?? throw new InvalidDataException("Archived use unknown");
        var sourceHash = prior.GetProperty("SourceHash").GetString()!;
        var evidence = Path.Combine(dir, "development-evidence.json");
        await SaveAsync(dir, "development-evidence.json", new { Archived = archived, SourceHash = sourceHash, StopReason = "max_tokens", NativeCompleted = true, Submitted = false,
            OriginalElapsed = originalElapsed, OriginalCalls = originalCalls, OriginalTokens = originalTokens, MaximumSeconds = 420, MaximumRequests = 12,
            TransportHash = ByteHash(await File.ReadAllBytesAsync(Path.Combine(archived, "repair", "transport-03.json"), ct)),
            SubmissionHash = ByteHash(await File.ReadAllBytesAsync(Path.Combine(archived, "submission.json"), ct)),
            Scope = "Development reproduction of a real historical submission failure. Not a new repair, held-out evaluation or substitute for original v6." }, ct);
        var current = new HarnessBundle("submission-recovery", [
            new(HarnessAssetKind.ContextPolicy, "context", JsonSerializer.Serialize(new HarnessContextPolicy(128000, 8192))),
            new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy(["submit_source"]))),
            new(HarnessAssetKind.CompletionCheck, "completion", JsonSerializer.Serialize(new HarnessCompletionPolicy(["durable-receipt", "unchanged-source", "original-budget"])))
        ]);
        var observation = new HarnessDevelopmentObservation(taskRequest.RootElement.GetProperty("TaskId").GetString()!,
            "Recover a durable submission after the actual recorded native Completed/max_tokens response. Preserve exact current source bytes and original420s/12 shared requests; only request submission, never claim repair success.",
            "Actual trace: max_tokens with final provider signal, no committed submit_source receipt; source is available and original budget remains.",
            [new("durable-receipt", false, evidence), new("unchanged-source", true, evidence)], evidence, false,
            new(0, originalElapsed, new(originalTokens, null, "PLAN")))
        { ExecutionEvidence = JsonSerializer.SerializeToElement(new { NativeCompleted = true, Truncated = true, Submitted = false, SourceHash = sourceHash,
            RequestsUsed = originalCalls, MaximumRequests = 12, ContinuationAttempts = 0, RemainingSeconds = 420 - originalElapsed, RequiredReserveSeconds = 10 }) };
        var validator = new SdkPatchValidator(Path.Combine(dir, "validation"));
        var captured = await validator.CaptureSourceAsync(source, commit, ["Policy.cs"], ct);
        var request = new ExecutableHarnessPatchRequest(captured, new(current, [observation]) { ProtectedObservations = [observation] });
        var plan = new SdkPatchValidationPlan(source, commit, ["Policy.cs"], [
            new("build", "dotnet", ["build", "HarnessWorker.csproj", "-c", "Release", "--nologo", "-v", "quiet"]),
            new("regression", "dotnet", ["run", "--project", "HarnessWorker.csproj", "-c", "Release", "--no-build", "--", "check"], BaselineExpectedExitCode: 1)
        ]);
        await SaveAsync(dir, "plan.json", new { Source = captured, PatchValidation = plan, Model = "mimo-v2.6-pro", Actor = config.Model,
            Revision = revision, GenerationFormat = revision >= 2 ? "Explicit file contents; host canonical diff, no repair of prior generated text" : "Model unified diff",
            Limits = new { GenerationCalls = 1, NewActorCalls = 2, GenerationTokens = 30000, ReplayTokens = 5000, OriginalSeconds = 420, OriginalRequests = 12 },
            Scope = "Executable-change integration proof only. No changed quality gates, no promotion, no reserved task or official delivery acceptance." }, ct);
        var snapshot = Path.Combine(dir, "runner-source"); Directory.CreateDirectory(snapshot);
        foreach (var file in Directory.GetFiles(Path.Combine(repo.FullName, "spike", "Dougong.Evolution.Experiment"), "*.cs")) File.Copy(file, Path.Combine(snapshot, Path.GetFileName(file)));
        foreach (var file in Directory.GetFiles(Path.Combine(repo.FullName, "src", "Dougong.Evolution"), "*.cs")) File.Copy(file, Path.Combine(snapshot, "sdk-" + Path.GetFileName(file)));
        foreach (var file in new[] { typeof(Program).Assembly.Location, typeof(HarnessEvolutionEngine).Assembly.Location, typeof(LoopAgentRuntime).Assembly.Location, typeof(ChatClientFactory).Assembly.Location }) File.Copy(file, Path.Combine(snapshot, Path.GetFileName(file)));
        var generation = Path.Combine(dir, "generation"); Directory.CreateDirectory(generation);
        using var http = new HttpClient(new TransportTraceHandler(generation, new SocketsHttpHandler(), "disabled")) { Timeout = TimeSpan.FromSeconds(120) };
        using var client = ChatClientFactory.Create(config with { Model = "mimo-v2.6-pro" }, http);
        var planner = new ExactExecutablePlanner(new ChatExecutableHarnessPatchPlanner(client, _ => null, "PLAN"), generation);
        var proposal = await planner.ProposeAsync(request, ct);
        await SaveAsync(dir, "proposal.json", proposal, CancellationToken.None);
        if (proposal.Usage.Tokens is not (>= 0 and <= 30000) || proposal.SourceTaskIds.Count != 1 || proposal.SourceTaskIds[0] != observation.TaskId)
            throw new InvalidDataException("Generation budget or development provenance invalid");
        var validated = await validator.ValidateAsync(plan, proposal.Patch, ct);
        await SaveAsync(dir, "patch-result.json", validated, CancellationToken.None);
        if (validated.Outcome != SdkPatchValidationOutcome.ReviewReady)
        {
            await SaveAsync(dir, "result.json", new { Passed = false, Stage = "PatchRejected", Result = validated, Promoted = false }, CancellationToken.None);
            return 1;
        }
        var packages = Path.Combine(dir, "packages");
        string[] artifacts = ["HarnessWorker.dll", "HarnessWorker.deps.json", "HarnessWorker.runtimeconfig.json"];
        var original = await HarnessExtensionPackages.CreateAsync(Path.Combine(validated.Directory, "baseline", "bin", "Release", "net11.0"), artifacts[0], artifacts, packages, ct);
        var candidate = await HarnessExtensionPackages.CreateAsync(Path.Combine(validated.Directory, "candidate", "bin", "Release", "net11.0"), artifacts[0], artifacts, packages, ct);
        var checkpoint = new HarnessExecutionCheckpoint(true, true, false, sourceHash, originalCalls, 12, 0, 420 - originalElapsed, 10);
        var oldDecision = await HarnessExtensionPackages.OpenLocalProcess(packages, original).DecideAsync(checkpoint, ct);
        var newDecision = await HarnessExtensionPackages.OpenLocalProcess(packages, candidate).DecideAsync(checkpoint, ct);
        await SaveAsync(dir, "decisions.json", new { checkpoint, original, candidate, oldDecision, newDecision }, ct);
        if (oldDecision.ContinueSubmission || !newDecision.ContinueSubmission) throw new InvalidDataException("Executable recovery did not change the observed failed decision");
        long? replayTokens = null; string? failure = null;
        try { replayTokens = await RunLiveHandoffReplayAsync(repo.FullName, dir, config, ct, HarnessExtensionPackages.OpenLocalProcess(packages, candidate)); }
        catch (Exception ex) when (ex is not OperationCanceledException) { failure = ex.GetType().Name; }
        await SaveAsync(dir, "result.json", new { Passed = replayTokens is >= 0 and <= 5000, Stage = "RealTruncationReplay", Failure = failure,
            OriginalPackage = original, CandidatePackage = candidate, Patch = validated, GenerationTokens = proposal.Usage.Tokens, ReplayTokens = replayTokens,
            Promoted = false, ReservedTasksUsed = false, OfficialDeliveryAccepted = false,
            Scope = "Model-generated code compiled and invoked to recover a genuine archived truncation using a new actual model tool submission. This is submission integration evidence, not repair quality, new held-out success or promotion." }, CancellationToken.None);
        Console.WriteLine("EXECUTABLE RECOVERY: " + (replayTokens is >= 0 and <= 5000) + "; evidence=" + dir);
        return replayTokens is >= 0 and <= 5000 ? 0 : 1;
    }
}
