using System.Security.Cryptography;
using System.Text.Json;
using Dougong.Agent;
using Dougong.Evolution;

var root = Path.Combine(Path.GetTempPath(), "dougong-evolution-package-" + Guid.NewGuid().ToString("N"));
try
{
    var rubric = new HarnessRubric("json", true, ["items"]);
    rubric.Calibrate(new("""{"items":[]}""", ["""{ "items": [] }"""], ["{}"]));
    var groups = new HarnessGrouping(3, new Dictionary<string,string> { ["ready"] = "Ready" }, "Other");
    if (groups.Project("header\nabc01\tready") != """{"Ready":["abc"],"Other":[]}""" ||
        typeof(HarnessService).Assembly != typeof(AutoHarness).Assembly)
        throw new InvalidDataException("Service package contract failed.");
    var store = new SkillVersionStore(root);
    var a = await store.ImportAsync("---\nname: repair\ndescription: Consumer sample.\n---\nVersion A\n");
    var b = await store.ImportAsync("---\nname: repair\ndescription: Consumer sample.\n---\nVersion B\n");
    await store.ActivateAsync(a, 0, "Consumer approves A");
    var pinned = await store.BindSessionAsync("consumer-session", "repair");
    await store.ActivateAsync(b, 1, "Consumer approves B");
    var reopened = await new SkillVersionStore(root).BindSessionAsync("consumer-session", "repair");
    if (pinned.Binding != reopened.Binding) throw new InvalidOperationException("Binding drifted.");
    var dispatcher = new ToolDispatcher(new Approver(), workspace: root);
    dispatcher.Register(reopened.CreateTool());
    var loaded = await dispatcher.DispatchAsync(new("consumer-load", "skill", JsonSerializer.SerializeToElement(new { name = "repair" })));
    if (loaded.Outcome != ToolCallOutcome.Succeeded || !loaded.Result!.Content.GetProperty("content").GetString()!.Contains("Version A", StringComparison.Ordinal))
        throw new InvalidOperationException("NuGet-pinned tool failed to load original bytes.");
    await store.RollbackAsync("repair", 2, "Consumer rolls back");
    if ((await store.GetActiveAsync("repair"))!.Version != a) throw new InvalidOperationException("Rollback failed.");
    var automatic = await new SkillEvolutionEngine(store, new Generator(), new Evaluator()).RunAsync(
        new SkillEvolutionPlan("repair", "consumer-holdout-v1", "consumer-checks-v1",
            [new("d1", "dev one"), new("d2", "dev two")], [new("v1", "validation one"), new("v2", "validation two")])
            { MaximumRounds = 1, Repeats = 1 });
    if (automatic.Outcome != SkillEvolutionOutcome.Promoted || (await store.GetActiveAsync("repair"))!.Revision != 4)
        throw new InvalidOperationException("Package automatic promotion failed.");
    await using (var session = await JsonlAgentStore.OpenAsync(Path.Combine(root, "feedback-session.jsonl"), "consumer-case"))
    {
        await session.CommitAsync(new(0, StoreRecordKind.UserInput, JsonSerializer.SerializeToElement("Require host check evidence")));
        await session.CommitAsync(new(0, StoreRecordKind.ModelResponse, JsonSerializer.SerializeToElement(new { text = "Done" })));
        await session.CommitAsync(new(0, StoreRecordKind.RunFinished, JsonSerializer.SerializeToElement(new { outcome = "Completed" })));
        using var feedback = new JsonlMessageFeedbackStore(Path.Combine(root, "consumer.feedback"));
        await feedback.PutAsync(new(2, FeedbackRating.Negative, "No check evidence", FeedbackCategory.TaskResult));
        var intake = new AutoHarnessIntake(Path.Combine(root, "intake"), new ConsumerDiagnosis(), new ConsumerPlan());
        var work = (await intake.ProcessAsync(session, feedback, new("package-consumer-v1"))).Items.Single();
        if (work.Outcome != HarnessIntakeOutcome.ReviewReady || !work.RequiresEvaluation || work.RequiresCodeReview)
            throw new InvalidOperationException("Package Auto Harness intake failed.");
        var duplicate = (await intake.ProcessAsync(session, feedback, new("package-consumer-v1"))).Items.Single();
        if (duplicate.Outcome != HarnessIntakeOutcome.AlreadyProcessed) throw new InvalidOperationException("Package intake duplicated work.");
    }
    var bundleStore = new HarnessBundleStore(Path.Combine(root, "bundles"));
    var bundle = new HarnessBundle("consumer", [
        new(HarnessAssetKind.SystemPrompt, "main", "initial"),
        new(HarnessAssetKind.ContextPolicy, "context", JsonSerializer.Serialize(new HarnessContextPolicy(32000, 512))),
        new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy([]))),
        new(HarnessAssetKind.CompletionCheck, "completion", JsonSerializer.Serialize(new HarnessCompletionPolicy(["task"]))),
    ]);
    var initialBundle = await bundleStore.ImportAsync(bundle);
    await bundleStore.ActivateAsync(initialBundle, 0, "Consumer bundle initial");
    var oldBundleSession = await bundleStore.BindSessionAsync("old", "consumer");
    var bundleResult = await new HarnessEvolutionEngine(bundleStore, new BundleOptimizer(), new BundleEvaluator()).RunAsync(
        new("consumer", "bundle-holdout-v1", "fixture-metrics-v1", [new("d1", "dev one"), new("d2", "dev two")], [new("v1", "validation one"), new("v2", "validation two")])
        { MaximumRounds = 1, Repeats = 1 });
    if (bundleResult.Outcome != HarnessEvolutionOutcome.Promoted || oldBundleSession.Binding.Version != initialBundle)
        throw new InvalidOperationException("Package bundle evolution failed.");
    var newBundleSession = await bundleStore.BindSessionAsync("new", "consumer");
    using var bundleClient = new BundleClient();
    var bundleRuntime = newBundleSession.CreateRuntime(bundleClient, [], new Approver());
    AgentRunOutcome? bundleNative = null;
    await foreach (var e in bundleRuntime.RunAsync(new("new", "turn", [], "load configuration", 2)))
        if (e is AgentEvent.RunFinished f) bundleNative = f.Outcome;
    if (bundleNative != AgentRunOutcome.Completed || !bundleClient.Prompt.Contains("changed", StringComparison.Ordinal))
        throw new InvalidOperationException("Package bundle did not configure actual prior-Agent runtime.");
    await bundleStore.RollbackAsync("consumer", 2, "Consumer whole-bundle rollback");
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        PackageConsumer = "PASS", ProjectReferences = 0, AutomaticPromotion = "PASS", AutoHarnessIntake = "PASS", HarnessBundleLifecycle = "PASS",
        EvolutionAssemblyHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(typeof(SkillVersionStore).Assembly.Location))),
        AgentAssemblyHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(typeof(SkillTool).Assembly.Location))),
    }));
}
finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }

sealed class Approver : IToolApprover
{
    public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest request, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(ToolApprovalDecision.Allow("Registered in-memory package test reader"));
}

sealed class Generator : ISkillCandidateGenerator
{
    public Task<SkillCandidateProposal> ProposeAsync(SkillCandidateRequest request, CancellationToken ct)
        => Task.FromResult(new SkillCandidateProposal(request.CurrentMarkdown.Replace("Version A", "Correct version"),
            "Fix observed host check", request.Failures.Select(f => f.TaskId).ToArray()));
}
sealed class Evaluator : ISkillTaskEvaluator
{
    public Task<SkillTaskResult> EvaluateAsync(SkillEvaluationRequest request, CancellationToken ct)
        => Task.FromResult(new SkillTaskResult(true, request.SkillMarkdown is null || request.SkillMarkdown.Contains("Correct version", StringComparison.Ordinal),
            "Consumer deterministic host check", request.TrialId));
}

sealed class ConsumerDiagnosis : IHarnessDiagnoser
{
    public Task<HarnessDiagnosis> DiagnoseAsync(HarnessEvidence evidence, CancellationToken ct)
        => Task.FromResult(new HarnessDiagnosis(HarnessRoute.Application, "Host identified missing completion check", [2]));
}
sealed class ConsumerPlan : IHarnessChangePlanner
{
    public Task<HarnessChangeProposal> ProposeAsync(HarnessEvidence evidence, HarnessDiagnosis diagnosis, CancellationToken ct)
        => Task.FromResult(new HarnessChangeProposal("Require actual check evidence", [2],
            [new(HarnessAssetKind.CompletionCheck, "completion", "require-host-evidence")]));
}

sealed class BundleOptimizer : IHarnessBundleOptimizer
{
    public Task<HarnessOptimizationProposal> ProposeAsync(HarnessOptimizationRequest r, CancellationToken ct)
        => Task.FromResult(new HarnessOptimizationProposal(HarnessBundleCompiler.Apply(r.CurrentBundle,
            new("Fix observed failure", [2], [new(HarnessAssetKind.SystemPrompt, "main", "changed")])), "Fix observed failure",
            r.Observations.Select(x => x.TaskId).ToArray(), new(0, 0, "USD")));
}
sealed class BundleEvaluator : IHarnessBundleEvaluator
{
    public Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest r, CancellationToken ct)
    {
        var pass = r.Bundle.Assets.Any(a => a.Content == "changed") || r.Task.Id.StartsWith('v');
        return Task.FromResult(new HarnessTaskEvaluation(true, pass, [new("task", pass, r.TrialId)],
            new(pass ? 1 : 0, 1, new(10, 0.001m, "USD")), "fixture checks", r.TrialId));
    }
}
sealed class BundleClient : Microsoft.Extensions.AI.IChatClient
{
    public string Prompt = "";
    public Task<Microsoft.Extensions.AI.ChatResponse> GetResponseAsync(IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages, Microsoft.Extensions.AI.ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public async IAsyncEnumerable<Microsoft.Extensions.AI.ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages,
        Microsoft.Extensions.AI.ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Prompt = string.Join("\n", messages.Select(m => m.Text)); await Task.CompletedTask;
        yield return new(Microsoft.Extensions.AI.ChatRole.Assistant, "complete");
    }
    public object? GetService(Type type, object? key = null) => null;
    public void Dispose() { }
}
