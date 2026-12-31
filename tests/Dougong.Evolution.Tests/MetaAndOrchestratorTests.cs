using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Dougong.Agent;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Tests;

public sealed class MetaAndOrchestratorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "meta-orchestrator-tests-" + Guid.NewGuid().ToString("N"));
    private string RepoDir => Path.Combine(_root, "sdk-repo");

    private static JsonElement J(object value) => JsonSerializer.SerializeToElement(value);

    private static async Task<(int Code, string Text)> RunAsync(string cwd, string exe, params string[] args)
    {
        var start = new ProcessStartInfo(exe) { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await stdout + await stderr);
    }

    private async Task<string> SetupSdkFixtureAsync()
    {
        Directory.CreateDirectory(RepoDir);
        await File.WriteAllTextAsync(Path.Combine(RepoDir, "Value.cs"),
            "internal static class Value { internal static int Answer() => 1; }\n");
        await File.WriteAllTextAsync(Path.Combine(RepoDir, "Program.cs"),
            "return Value.Answer() == 2 ? 0 : 1;\n");
        await File.WriteAllTextAsync(Path.Combine(RepoDir, ".gitignore"), "bin/\nobj/\n");
        await File.WriteAllTextAsync(Path.Combine(RepoDir, "Fixture.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings><IsPackable>false</IsPackable><NuGetAudit>false</NuGetAudit></PropertyGroup></Project>");
        foreach (var args in new[]
        {
            new[] { "init", "-q" },
            ["config", "user.email", "meta@example.invalid"],
            ["config", "user.name", "MetaFixture"],
            ["add", "."],
            ["-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "commit", "-qm", "meta base"]
        })
            Assert.Equal(0, (await RunAsync(RepoDir, "git", args)).Code);
        return (await RunAsync(RepoDir, "git", "rev-parse", "HEAD")).Text.Trim();
    }

    private SdkPatchValidationPlan PatchPlan(string commit) => new(RepoDir, commit, ["Value.cs"],
    [
        new("build", "dotnet", ["build", "Fixture.csproj", "-c", "Release", "--nologo", "-v", "quiet"]),
        new("regression", "dotnet", ["run", "--project", "Fixture.csproj", "-c", "Release", "--no-build"], BaselineExpectedExitCode: 1)
    ]);

    private static ScriptedToolClient FixClient() => new(
    [
        [Call("m1", "read_file", new { path = "Value.cs", startLine = 1, endLine = 20 })],
        [
            Call("m2", "edit_file", new { path = "Value.cs", before = "Answer() => 1;", after = "Answer() => 2;" }),
            Call("m3", "run_check", new { name = "build" }),
            Call("m4", "run_check", new { name = "regression" })
        ],
        [Call("m5", "submit_patch", new { hypothesis = "Return 2 from Value.Answer().", evidenceIds = new[] { "regression" } })]
    ]);

    private async Task<(JsonlAgentStore Store, JsonlMessageFeedbackStore Feedback)> SessionAsync(string id, string prompt, string note)
    {
        Directory.CreateDirectory(_root);
        var store = await JsonlAgentStore.OpenAsync(Path.Combine(_root, id + ".jsonl"), id);
        await store.CommitAsync(new(0, StoreRecordKind.UserInput, J(prompt)));
        await store.CommitAsync(new(0, StoreRecordKind.ModelResponse, J(new { text = "Attempted fix" })));
        await store.CommitAsync(new(0, StoreRecordKind.ToolCallStarted, J(new { id = "call", tool = "check", mayHaveIrreversibleEffects = false })));
        await store.CommitAsync(new(0, StoreRecordKind.ToolCallCompleted, J(new { id = "call", tool = "check", outcome = "Failed", content = "CS1002 build failed; key sk-secret1234567890abcd" })));
        await store.CommitAsync(new(0, StoreRecordKind.RunFinished, J(new { outcome = "Completed" })));
        var feedback = new JsonlMessageFeedbackStore(Path.Combine(_root, id + ".feedback"));
        await feedback.PutAsync(new(2, FeedbackRating.Negative, note, FeedbackCategory.TaskResult));
        return (store, feedback);
    }

    [Fact]
    public async Task MetaHarnessCampaign_runs_agentic_repair_two_clone_validation_behavior_pairing_and_one_use_holdout()
    {
        var commit = await SetupSdkFixtureAsync();
        var metaRoot = Path.Combine(_root, "meta");
        var deliveryDir = Path.Combine(_root, "meta-delivery");
        var campaign = new MetaHarnessCampaign(metaRoot, FixClient(), u => new(u.TotalTokenCount, 0.001m, "USD"));

        var behaviorPlan = new MetaBehaviorPlan(
            "meta-holdout-v1",
            [new("dev-1", "Check behavior 1"), new("dev-2", "Check behavior 2")],
            [new("val-1", "Holdout behavior 1"), new("val-2", "Holdout behavior 2")],
            new HarnessPromotionPolicy { MinimumDevelopmentQualityGain = 0.05m, MaximumDurationRatio = 5.0m, MaximumTokenRatio = 1.25m, RequireCostMetrics = false });

        var evaluator = new CloneProcessBehaviorEvaluator();
        var delivery = new LocalMetaDraftDelivery(deliveryDir);

        var result = await campaign.RunAsync(
            "meta-fix-1",
            PatchPlan(commit),
            new Dictionary<string, string> { ["regression"] = "Program returned exit code 1" },
            behaviorPlan,
            evaluator,
            new AgenticPatchOptions { MaxTokens = 20_000, MaxToolRounds = 8, MaxCheckRuns = 8 },
            delivery);

        Assert.Equal("Delivered", result.Stage);
        Assert.NotNull(result.Behavior);
        Assert.True(result.Behavior.Passed);
        Assert.Equal(0m, result.Behavior.BaselineDevelopmentQuality);
        Assert.Equal(1m, result.Behavior.CandidateDevelopmentQuality);
        Assert.Equal(0m, result.Behavior.BaselineValidationQuality);
        Assert.Equal(1m, result.Behavior.CandidateValidationQuality);
        Assert.NotNull(result.Draft);
        Assert.Contains(result.Draft.PatchHash, result.Draft.Body);
        Assert.Contains("Paired Real-Behavior Evaluation", result.Draft.Body);
        Assert.Equal(4, evaluator.ObservedPasses.Count); // dev base/cand + val base/cand

        var deliveredFolder = Path.Combine(deliveryDir, result.Draft.PatchHash[..16].ToLowerInvariant());
        Assert.True(File.Exists(Path.Combine(deliveredFolder, "candidate.diff")));
        Assert.True(File.Exists(Path.Combine(deliveredFolder, "pull-request.md")));
        Assert.True(File.Exists(Path.Combine(deliveredFolder, "behavior.json")));
        Assert.True(File.Exists(Path.Combine(deliveredFolder, "delivery.json")));

        // Reusing the same one-use EvaluationSetId in a new campaign must be rejected
        var secondCampaign = new MetaHarnessCampaign(metaRoot, FixClient(), u => new(u.TotalTokenCount, 0.001m, "USD"));
        var reused = await secondCampaign.RunAsync(
            "meta-fix-2",
            PatchPlan(commit),
            new Dictionary<string, string> { ["regression"] = "Program returned exit code 1" },
            behaviorPlan,
            new CloneProcessBehaviorEvaluator(),
            new AgenticPatchOptions { MaxTokens = 20_000, MaxToolRounds = 8, MaxCheckRuns = 8 },
            delivery);
        Assert.Equal("BehaviorRejected", reused.Stage);
        Assert.Contains("already been consumed", reused.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Null(reused.Draft);
    }

    [Fact]
    public async Task MetaHarnessCampaign_blocks_delivery_when_behavior_regresses_or_exceeds_token_gate()
    {
        var commit = await SetupSdkFixtureAsync();
        var metaRoot = Path.Combine(_root, "meta-regress");
        var campaign = new MetaHarnessCampaign(metaRoot, FixClient(), u => new(u.TotalTokenCount, 0.001m, "USD"));
        var deliveryCalled = 0;
        var delivery = new DelegateDelivery(_ => { deliveryCalled++; return Task.FromResult<Uri?>(new Uri("https://example.invalid/pr/1")); });

        var behaviorPlan = new MetaBehaviorPlan(
            "meta-holdout-regress",
            [new("dev-1", "Protected task")],
            [new("val-1", "Holdout task")],
            new HarnessPromotionPolicy { MinimumDevelopmentQualityGain = 0.05m, MaximumDurationRatio = 1.5m, MaximumTokenRatio = 1.25m, RequireCostMetrics = false });

        var regressingEvaluator = new RegressingBehaviorEvaluator();
        var result = await campaign.RunAsync(
            "meta-regress-1",
            PatchPlan(commit),
            new Dictionary<string, string> { ["regression"] = "Program returned exit code 1" },
            behaviorPlan,
            regressingEvaluator,
            delivery: delivery);

        Assert.Equal("BehaviorRejected", result.Stage);
        Assert.NotNull(result.Behavior);
        Assert.False(result.Behavior.Passed);
        Assert.Contains("regression", result.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, deliveryCalled);
        Assert.Null(result.Draft);
    }

    [Fact]
    public async Task AutoHarnessOrchestrator_clusters_sdk_failures_dispatches_meta_deduplicates_and_preserves_interrupted_claims()
    {
        var commit = await SetupSdkFixtureAsync();
        var first = await SessionAsync("orch-s1", "Fix regression in Value.Answer", "Build failed with secret sk-secret1234567890abcd");
        var second = await SessionAsync("orch-s2", "Fix Value.Answer returning 1", "Check failed on second session");

        await using (first.Store) using (first.Feedback)
        await using (second.Store) using (second.Feedback)
        {
            var orchRoot = Path.Combine(_root, "orchestrator");
            var metaRoot = Path.Combine(_root, "orch-meta");
            var deliveryDir = Path.Combine(_root, "orch-delivery");
            var metaDispatches = 0;

            var orchestrator = new AutoHarnessOrchestrator(
                orchRoot,
                new EvidenceHarnessDiagnoser(),
                sdkHandler: async (order, ct) =>
                {
                    metaDispatches++;
                    Assert.Equal(HarnessRoute.Sdk, order.Cluster.Route);
                    Assert.Equal(2, order.Cluster.Sessions);
                    Assert.Equal(2, order.ExtractedTasks.Count);
                    Assert.All(order.FailureSummaries, s => Assert.DoesNotContain("sk-secret1234567890abcd", s));

                    var meta = new MetaHarnessCampaign(metaRoot, FixClient(), u => new(u.TotalTokenCount, 0.001m, "USD"));
                    var delivery = new LocalMetaDraftDelivery(deliveryDir);
                    var metaResult = await meta.RunAsync(
                        "orch-meta-1",
                        PatchPlan(commit),
                        new Dictionary<string, string> { ["regression"] = string.Join("\n", order.FailureSummaries) },
                        delivery: delivery,
                        ct: ct);
                    return new HarnessClusterOutcome(
                        order.ClusterId,
                        order.Cluster.Route,
                        order.Cluster.Signal,
                        metaResult.Stage,
                        metaResult.Reason,
                        DeliveryLocation: deliveryDir);
                });

            var policy = new AutoHarnessPolicy("orch-policy-v1");
            var sources = new AutoHarnessSessionSource[] { new(first.Store, first.Feedback), new(second.Store, second.Feedback) };

            var run1 = await orchestrator.RunOnceAsync(sources, policy);
            Assert.True(run1.Schedule.Complete);
            Assert.Equal(1, metaDispatches);
            var dispatched = Assert.Single(run1.Dispatched);
            Assert.Equal("Delivered", dispatched.Stage);
            Assert.Equal(HarnessRoute.Sdk, dispatched.Route);

            // Second poll on identical sessions must deduplicate and NOT invoke handler again
            var run2 = await orchestrator.RunOnceAsync(sources, policy);
            Assert.Equal(1, metaDispatches);
            var prior = Assert.Single(run2.Dispatched);
            Assert.Equal("AlreadyProcessed", prior.Stage);

            // Simulate an interrupted claim (delete result.json, keep claim.json) -> must report InterruptedClaim without replaying
            var clusterDir = Path.Combine(orchRoot, "clusters", dispatched.ClusterId);
            File.Delete(Path.Combine(clusterDir, "result.json"));
            var run3 = await orchestrator.RunOnceAsync(sources, policy);
            Assert.Equal(1, metaDispatches);
            var interrupted = Assert.Single(run3.Dispatched);
            Assert.Equal("InterruptedClaim", interrupted.Stage);
        }
    }

    private static FunctionCallContent Call(string id, string name, object args)
    {
        var dict = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args))!;
        return new FunctionCallContent(id, name, dict);
    }

    public void Dispose() => OwnedTestDirectory.Delete(_root);

    private sealed class CloneProcessBehaviorEvaluator : IMetaBehaviorEvaluator
    {
        public List<(string Phase, string Side, string Dir)> ObservedPasses { get; } = [];

        public async Task<MetaBehaviorEvaluationResult> EvaluateAsync(MetaBehaviorEvaluationRequest request, CancellationToken ct)
        {
            ObservedPasses.Add((request.Phase, request.Side, request.WorkspaceDirectory));
            var run = await RunAsync(request.WorkspaceDirectory, "dotnet", "run", "--project", "Fixture.csproj", "-c", "Release", "--no-build");
            var passed = run.Code == 0;
            var evals = request.Tasks.Select(t => new HarnessTaskEvaluation(
                Completed: true,
                Passed: passed,
                Checks: [new HarnessCheckResult("cli-exit", passed, $"{request.Phase}-{request.Side}-{t.Id}")],
                Metrics: new HarnessTaskMetrics(passed ? 1m : 0m, 0.2m, new HarnessResourceUsage(100, 0.0001m, "USD")),
                Feedback: passed ? "Behavior passed" : "Behavior failed",
                EvidenceId: $"ev-{request.Phase}-{request.Side}-{t.Id}")).ToArray();
            return new MetaBehaviorEvaluationResult(evals);
        }
    }

    private sealed class RegressingBehaviorEvaluator : IMetaBehaviorEvaluator
    {
        public Task<MetaBehaviorEvaluationResult> EvaluateAsync(MetaBehaviorEvaluationRequest request, CancellationToken ct)
        {
            var isBaseline = request.Side == "baseline";
            var evals = request.Tasks.Select(t => new HarnessTaskEvaluation(
                Completed: true,
                Passed: isBaseline, // candidate regresses on previously passing task
                Checks: [new HarnessCheckResult("protected", isBaseline, $"ev-{request.Side}-{t.Id}")],
                Metrics: new HarnessTaskMetrics(isBaseline ? 1m : 0m, 0.2m, new HarnessResourceUsage(100, 0.0001m, "USD")),
                Feedback: isBaseline ? "ok" : "regressed",
                EvidenceId: $"ev-{request.Side}-{t.Id}")).ToArray();
            return Task.FromResult(new MetaBehaviorEvaluationResult(evals));
        }
    }

    private sealed class NoApplication : IHarnessBundleEvaluator
    {
        public Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest request, CancellationToken ct)
            => throw new InvalidOperationException("Unexpected application dispatch.");
    }

    [Fact]
    public async Task Observe_routes_feedback_to_source_without_a_manual_file_list()
    {
        await SetupSdkFixtureAsync();
        Directory.CreateDirectory(Path.Combine(RepoDir, "src"));
        File.Move(Path.Combine(RepoDir, "Value.cs"), Path.Combine(RepoDir, "src/Value.cs"));
        await File.WriteAllTextAsync(Path.Combine(RepoDir, "Program.cs"),
            "Console.WriteLine(nameof(Value)); return Value.Answer() == 2 ? 0 : 1;");
        Assert.Equal(0, (await RunAsync(RepoDir, "git", "add", ".")).Code);
        Assert.Equal(0, (await RunAsync(RepoDir, "git", "-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "commit", "-qm", "source")).Code);
        var first = await SessionAsync("goal-a", "First failure", "SDK build failed");
        var second = await SessionAsync("goal-b", "Second failure", "Check failed");
        await using (first.Store) using (first.Feedback)
        await using (second.Store) using (second.Feedback)
        {
            using var model = new ScriptedToolClient([[Call("edit", "propose_edits", new
            {
                hypothesis = "Correct the value", evidenceIds = new[] { "regression" },
                edits = new[] { new { path = "src/Value.cs", before = "Answer() => 1;", after = "Answer() => 2;" } }
            })]]);
            var runtime = new AutoHarness(new HarnessBundleStore(_root), model, new NoApplication(),
                u => new(u.TotalTokenCount, 0, "USD"), _root);
            var observer = runtime.Observe(_root, new EvidenceHarnessDiagnoser(), new("observe", "Repair regressions")
            {
                Source = new(RepoDir, PatchPlan("").Checks, [new("reserved", "dotnet", ["bin/Release/net11.0/Fixture.dll"], 1)])
            });
            AutoHarnessSessionSource[] sessions = [new(first.Store, first.Feedback), new(second.Store, second.Feedback)];
            var policy = new AutoHarnessPolicy("observe-v1");
            var outcome = Assert.Single((await observer.RunOnceAsync(sessions, policy)).Dispatched);
            Assert.Equal(HarnessRoute.Sdk, outcome.Route);
            Assert.True(outcome.Stage == "Verified", outcome.Reason);
            Assert.True(File.Exists(Path.Combine(outcome.DeliveryLocation!, "candidate.diff")));
            Assert.Equal("AlreadyProcessed", Assert.Single((await observer.RunOnceAsync(sessions, policy)).Dispatched).Stage);
            Assert.Contains("=> 1;", await File.ReadAllTextAsync(Path.Combine(RepoDir,"src/Value.cs")));
        }
    }

    private sealed class DelegateDelivery(Func<MetaPullRequestDraft, Task<Uri?>> handler) : IMetaPatchDelivery
    {
        public Task<Uri?> DeliverAsync(MetaPullRequestDraft draft, CancellationToken ct) => handler(draft);
    }

    private sealed class ScriptedToolClient(IReadOnlyList<FunctionCallContent[]> turns, long tokensPerCall = 100) : IChatClient
    {
        private int _index;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [..turns[_index++]]))
                { Usage = new UsageDetails { TotalTokenCount = tokensPerCall } });

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            var step = _index++;
            if (step < turns.Count)
                yield return new ChatResponseUpdate(ChatRole.Assistant, [..turns[step]]) { FinishReason = ChatFinishReason.ToolCalls };
            else
                yield return new ChatResponseUpdate(ChatRole.Assistant, "Done.") { FinishReason = ChatFinishReason.Stop };
            yield return new ChatResponseUpdate(ChatRole.Assistant,
                [new UsageContent(new UsageDetails { InputTokenCount = tokensPerCall / 2, OutputTokenCount = tokensPerCall - tokensPerCall / 2, TotalTokenCount = tokensPerCall })]);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
