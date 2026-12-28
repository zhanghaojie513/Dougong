using System.Diagnostics;
using System.Text.Json;
using Dougong.Evolution;

namespace Dougong.Evolution.Tests;

public sealed class ExecutableHarnessTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "executable-harness-tests-" + Guid.NewGuid().ToString("N"));
    // Exercise real git application with missing final newlines, not just hunk string comparisons.
    private const string Before = "internal static class Policy { internal static bool Continue(bool truncated) => false; }";
    private const string After = "internal static class Policy { internal static bool Continue(bool truncated) => truncated; }";
    private static async Task<string> Git(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(); Assert.Equal(0, process.ExitCode); await error; return (await output).Trim();
    }
    private async Task<ExecutableHarnessCampaignPlan> Setup(string id = "accepted")
    {
        var source = Path.Combine(_root, id + "-source"); Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "Policy.cs"), Before);
        await File.WriteAllTextAsync(Path.Combine(source, "Worker.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings><NuGetAudit>false</NuGetAudit></PropertyGroup></Project>");
        await File.WriteAllTextAsync(Path.Combine(source, "Program.cs"), "using System.Text.Json;\nif(args.Length > 0) return Policy.Continue(true) ? 0 : 1;\nusing var j=JsonDocument.Parse(Console.ReadLine()!);\nConsole.WriteLine(JsonSerializer.Serialize(new {continueSubmission=Policy.Continue(j.RootElement.GetProperty(\"truncated\").GetBoolean())}));\nreturn 0;\n");
        await File.WriteAllTextAsync(Path.Combine(source, ".gitignore"), "bin/\nobj/\n");
        await Git(source, "init", "-q"); await Git(source, "add", ".");
        await Git(source, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "commit", "-qm", "fixture");
        var commit = await Git(source, "rev-parse", "HEAD");
        return new(id, new(source, commit, ["Policy.cs"], [
            new("build", "dotnet", ["build", "Worker.csproj", "-v", "quiet", "--nologo"]),
            new("regression", "dotnet", ["run", "--no-build", "--project", "Worker.csproj", "--", "check"], BaselineExpectedExitCode: 1)
        ]), new("worker", "reserved-" + id, "executable-fixture-v1", [new("dev-failure", "truncated-dev"), new("dev-protection", "submitted-dev")], [new("held-failure", "truncated-held"), new("held-protection", "submitted-held")])
        { Repeats = 1, MaximumRounds = 1, MaximumCampaignTokens = 10000, MaximumCampaignCost = null, Currency = "TEST", Promotion = HarnessPromotionMode.CandidateOnly,
            Gates = new() { MinimumDevelopmentQualityGain = .05m, MaximumDurationRatio = 1.5m, MaximumTokenRatio = 1.25m, RequireCostMetrics = false } },
            "bin/Debug/net11.0", "Worker.dll", ["Worker.dll", "Worker.deps.json", "Worker.runtimeconfig.json"]);
    }
    private async Task<HarnessBundleStore> Store(string id)
    {
        var store = new HarnessBundleStore(Path.Combine(_root, id + "-store"));
        var version = await store.ImportAsync(new("worker", [
            new(HarnessAssetKind.ContextPolicy, "context", JsonSerializer.Serialize(new HarnessContextPolicy(128000, 8192))),
            new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy(["submit_source"]))),
            new(HarnessAssetKind.CompletionCheck, "completion", JsonSerializer.Serialize(new HarnessCompletionPolicy(["receipt"])))
        ]));
        await store.ActivateAsync(version, 0, "Fixture baseline"); return store;
    }
    private sealed class Planner : IExecutableHarnessPatchPlanner
    {
        public int Calls;
        public Task<ExecutableHarnessPatchProposal> ProposeAsync(ExecutableHarnessPatchRequest r, CancellationToken ct)
        { Calls++; Assert.DoesNotContain(r.Development.Observations, o => o.TaskId.StartsWith("held")); return Task.FromResult(new ExecutableHarnessPatchProposal(HarnessSourceEdits.CreatePatch(r.Source, [new("Policy.cs", After)]), "Recover truncated output", ["dev-failure"], new(100, null, "TEST"))); }
    }
    private sealed class Evaluator(string packages, bool regress = false) : IHarnessBundleEvaluator
    {
        public int Calls;
        public async Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest r, CancellationToken ct)
        {
            Calls++;
            var submitted = r.Task.Prompt.StartsWith("submitted", StringComparison.Ordinal); bool pass = submitted;
            var asset = r.Bundle.Assets.SingleOrDefault(a => a.Kind == HarnessAssetKind.ExecutionExtension);
            if (asset is not null)
            {
                var reference = JsonSerializer.Deserialize<HarnessExtensionReference>(asset.Content, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
                var extension = HarnessExtensionPackages.OpenLocalProcess(packages, reference);
                var decision = await extension.DecideAsync(new(true, true, submitted, "source", 3, 12, 0, 100, 10), ct);
                pass = submitted || decision.ContinueSubmission;
                if (regress && submitted) pass = false;
            }
            // Synthetic metrics belong to a mechanism test; real-run adapters supply measured metrics.
            return new(true, pass, [new("receipt", pass, r.TrialId)], new(pass ? 1 : 0, 100, new(100, null, "TEST")), "fixture", r.TrialId);
        }
    }
    [Fact]
    public async Task Executable_patch_is_built_run_evaluated_and_delivered_only_after_held_out_acceptance()
    {
        var plan = await Setup(); var store = await Store(plan.Id); var planner = new Planner();
        var evaluator = new Evaluator(Path.Combine(_root, "campaigns", "packages"));
        var campaign = new ExecutableHarnessCampaign(Path.Combine(_root, "campaigns"), store, planner, evaluator, new LocalHarnessChangeDelivery(Path.Combine(_root, "deliveries")));
        var result = await campaign.RunAsync(plan);
        Assert.True(result.Stage == "Delivered", JsonSerializer.Serialize(new { result, journal = await store.ReadRunJournalAsync(result.Evaluation!.RunId) })); Assert.Equal(HarnessEvolutionOutcome.ValidatedCandidate, result.Evaluation!.Outcome);
        Assert.Equal(8, evaluator.Calls); Assert.Equal(1, planner.Calls);
        Assert.True(File.Exists(Path.Combine(result.Delivery!.Location, "pull-request.md")));
        Assert.Null(result.Delivery.PullRequestUrl);
        Assert.Equal(result, await campaign.RunAsync(plan)); Assert.Equal(8, evaluator.Calls);
        var active = await store.GetActiveAsync("worker"); Assert.Equal(1, active!.Revision);
        var path = HarnessExtensionPackages.Resolve(Path.Combine(_root, "campaigns", "packages"), new(result.Delivery.PackageHash));
        await File.AppendAllTextAsync(path, "tamper");
        await Assert.ThrowsAsync<InvalidDataException>(() => HarnessExtensionPackages.VerifyAsync(Path.GetDirectoryName(path)!, new(result.Delivery.PackageHash)));
    }
    [Fact]
    public async Task Behavior_regression_cannot_be_overridden_by_successful_build_or_patch_checks()
    {
        var plan = await Setup("regression"); var store = await Store(plan.Id); var evaluator = new Evaluator(Path.Combine(_root, "campaigns", "packages"), regress: true);
        var result = await new ExecutableHarnessCampaign(Path.Combine(_root, "campaigns"), store, new Planner(), evaluator, new LocalHarnessChangeDelivery(Path.Combine(_root, "deliveries"))).RunAsync(plan);
        Assert.Equal("NotDelivered", result.Stage); Assert.Equal(HarnessEvolutionOutcome.NoImprovement, result.Evaluation!.Outcome);
        Assert.Equal(4, evaluator.Calls); Assert.False(Directory.Exists(Path.Combine(_root, "deliveries")));
    }
    private sealed class FailFirstDelivery(IHarnessChangeDelivery inner) : IHarnessChangeDelivery
    {
        private int _calls;
        public Task<HarnessDeliveryReceipt> DeliverAsync(HarnessDeliveryRequest request, CancellationToken ct)
            => ++_calls == 1 ? throw new IOException("Interrupted delivery") : inner.DeliverAsync(request, ct);
    }
    [Fact]
    public async Task Delivery_resumes_without_reusing_held_out_tasks_and_frozen_identity_cannot_be_reassigned()
    {
        var plan = await Setup("delivery-recovery"); var store = await Store(plan.Id); var planner = new Planner();
        var evaluator = new Evaluator(Path.Combine(_root, "campaigns", "packages"));
        var campaign = new ExecutableHarnessCampaign(Path.Combine(_root, "campaigns"), store, planner, evaluator,
            new FailFirstDelivery(new LocalHarnessChangeDelivery(Path.Combine(_root, "deliveries"))));
        await Assert.ThrowsAsync<IOException>(() => campaign.RunAsync(plan));
        var recovered = await campaign.RunAsync(plan);
        Assert.Equal("Delivered", recovered.Stage); Assert.Equal(8, evaluator.Calls); Assert.Equal(1, planner.Calls);
        await Assert.ThrowsAsync<InvalidOperationException>(() => campaign.RunAsync(plan with { ArtifactDirectory = "different-output" }));
        Assert.Equal(8, evaluator.Calls);
    }
    [Theory]
    [InlineData(true, 3, 0, 100)]
    [InlineData(false, 12, 0, 100)]
    [InlineData(false, 3, 2, 100)]
    [InlineData(false, 3, 0, 9)]
    public async Task Host_boundary_prevents_execution_with_receipt_or_exhausted_budget(bool submitted, int calls, int attempts, int seconds)
    {
        // Missing package is deliberate: denied execution must not even resolve an executable.
        var extension = HarnessExtensionPackages.OpenLocalProcess(_root, new(new string('A', 64)));
        Assert.False((await extension.DecideAsync(new(true, true, submitted, "hash", calls, 12, attempts, seconds, 10), default)).ContinueSubmission);
    }
    public void Dispose() { OwnedTestDirectory.Delete(_root); }
}
