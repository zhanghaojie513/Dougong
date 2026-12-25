using System.Diagnostics;
using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution.Tests;

public sealed class AutoHarnessCliTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dougong-e4-cli-" + Guid.NewGuid().ToString("N"));
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public AutoHarnessCliTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { OwnedTestDirectory.Delete(_root); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task Cli_Harness_EndToEnd_Diagnose_Status_WorkOrders_Approve_And_Rollback()
    {
        var cliDll = ResolveCliDll();
        var harnessRoot = Path.Combine(_root, "auto-harness");
        var sessionsDir = Path.Combine(_root, "sessions");
        Directory.CreateDirectory(sessionsDir);

        // 1. Help works cleanly and exposes run-app & run-meta.
        var help = await RunCliAsync(cliDll, "harness", "--help");
        Assert.Equal(0, help.ExitCode);
        Assert.Contains("work-orders", help.Stdout);
        Assert.Contains("run-app", help.Stdout);
        Assert.Contains("评审制品", help.Stdout);
        Assert.Contains("rollback", help.Stdout);

        var badApp = await RunCliAsync(cliDll, "harness", "run-app");
        Assert.Equal(2, badApp.ExitCode);

        // 2. Seed two sessions with committed tool failure + negative feedback.
        await SeedFailingSessionAsync(sessionsDir, "s1", "Prompt with sk-secret12345678");
        await SeedFailingSessionAsync(sessionsDir, "s2", "Prompt with alice@example.com");

        var diag = await RunCliAsync(cliDll, "harness", "diagnose", "--sessions", sessionsDir, "--root", harnessRoot, "--json");
        Assert.True(diag.ExitCode == 0, diag.Stderr + "\n" + diag.Stdout);
        using (var doc = JsonDocument.Parse(diag.Stdout))
        {
            Assert.Equal(2, doc.RootElement.GetProperty("sessionsScanned").GetInt32());
            Assert.True(doc.RootElement.GetProperty("dispatched").GetArrayLength() >= 1);
        }

        // 3. Work-orders & status report redacted work order and OutOfProcessWorker default.
        var wo = await RunCliAsync(cliDll, "harness", "work-orders", "--root", harnessRoot, "--json");
        Assert.Equal(0, wo.ExitCode);
        Assert.DoesNotContain("sk-secret12345678", wo.Stdout);
        Assert.DoesNotContain("alice@example.com", wo.Stdout);

        var st = await RunCliAsync(cliDll, "harness", "status", "--root", harnessRoot, "--json");
        Assert.Equal(0, st.ExitCode);
        using (var doc = JsonDocument.Parse(st.Stdout))
        {
            Assert.Equal("OutOfProcessWorker", doc.RootElement.GetProperty("isolationDefault").GetString());
            Assert.True(doc.RootElement.GetProperty("stagedWorkOrders").GetInt32() >= 1);
        }

        // 4. Seed store with active v1 + validated candidate v2 and pending proposal, then test approve + rollback.
        var store = new HarnessBundleStore(Path.Combine(harnessRoot, "store"));
        HarnessBundle MakeBundle(string prompt) => new("demo", [
            new(HarnessAssetKind.SystemPrompt, "main", prompt),
            new(HarnessAssetKind.ContextPolicy, "context", JsonSerializer.Serialize(new HarnessContextPolicy(128_000, 4096), Json)),
            new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy(["read_file"]), Json)),
            new(HarnessAssetKind.CompletionCheck, "checks", JsonSerializer.Serialize(new HarnessCompletionPolicy(["format"]), Json))
        ]);
        var b1 = MakeBundle("v1 prompt");
        var b2 = MakeBundle("v2 improved prompt");
        var v1 = await store.ImportAsync(b1);
        var v2 = await store.ImportAsync(b2);
        await store.ActivateAsync(v1, 0, "seed v1");

        var eval = new HarnessEvolutionResult("run-1", HarnessEvolutionOutcome.ValidatedCandidate, v1, v2, 2, 1, 100, 0m, "validated");
        var propDir = Path.Combine(harnessRoot, "proposals");
        Directory.CreateDirectory(propDir);
        await File.WriteAllTextAsync(Path.Combine(propDir, "prop-1.json"), JsonSerializer.Serialize(new
        {
            proposalId = "prop-1",
            campaignId = "camp-1",
            bundleName = "demo",
            candidate = v2,
            evaluation = eval,
            delivery = (HarnessDeliveryReceipt?)null,
            createdAtUtc = DateTimeOffset.UtcNow
        }, Json));

        // Approve without reason fails closed (exit 2).
        var missingReason = await RunCliAsync(cliDll, "harness", "approve", "--root", harnessRoot, "--proposal", "prop-1");
        Assert.Equal(2, missingReason.ExitCode);

        // Approve with reason activates v2 atomically.
        var approved = await RunCliAsync(cliDll, "harness", "approve", "--root", harnessRoot, "--proposal", "prop-1", "--reason", "Reviewed diff and scores", "--json");
        Assert.True(approved.ExitCode == 0, approved.Stderr + "\n" + approved.Stdout);
        var afterApprove = await store.GetActiveAsync("demo");
        Assert.NotNull(afterApprove);
        Assert.Equal(v2, afterApprove!.Version);
        Assert.Equal(2, afterApprove.Revision);

        // Double-approval and path-traversal proposal IDs are rejected fail-closed.
        var dupApprove = await RunCliAsync(cliDll, "harness", "approve", "--root", harnessRoot, "--proposal", "prop-1", "--reason", "Repeat");
        Assert.NotEqual(0, dupApprove.ExitCode);
        var traversalApprove = await RunCliAsync(cliDll, "harness", "approve", "--root", harnessRoot, "--proposal", "../../evil", "--reason", "Escape");
        Assert.Equal(2, traversalApprove.ExitCode);
        var badArtifactDir = await RunCliAsync(cliDll, "harness", "run-app",
            "--repo", _root, "--allowed", "a.cs", "--test-cmd", "echo ok", "--artifact-dir", "/etc",
            "--entry", "a.dll", "--artifacts", "a.dll", "--bundle", "demo", "--failure", "fail");
        Assert.Equal(2, badArtifactDir.ExitCode);

        // Non-activatable review artifact (IncompleteEvaluation, as registered by run-app without holdout evaluation)
        // MUST be rejected by HarnessHostActivationGate on approve without changing the active bundle.
        var incompleteEval = new HarnessEvolutionResult("run-app-review", HarnessEvolutionOutcome.IncompleteEvaluation, v2, v1, 0, 1, 50, 0m, "review artifact only");
        await File.WriteAllTextAsync(Path.Combine(propDir, "review-only-1.json"), JsonSerializer.Serialize(new
        {
            proposalId = "review-only-1",
            campaignId = "run-app-review",
            bundleName = "demo",
            candidate = v1,
            evaluation = incompleteEval,
            delivery = (HarnessDeliveryReceipt?)null,
            createdAtUtc = DateTimeOffset.UtcNow
        }, Json));
        var rejectIncomplete = await RunCliAsync(cliDll, "harness", "approve", "--root", harnessRoot, "--proposal", "review-only-1", "--reason", "Attempt premature activation");
        Assert.NotEqual(0, rejectIncomplete.ExitCode);
        Assert.False(File.Exists(Path.Combine(propDir, "review-only-1.decision.json")));
        var stillV2 = await store.GetActiveAsync("demo");
        Assert.NotNull(stillV2);
        Assert.Equal(v2, stillV2!.Version);
        Assert.Equal(2, stillV2.Revision);

        // Explicit reject MUST succeed (exit 0) for both IncompleteEvaluation artifacts and ValidatedCandidate proposals.
        var dismissedReview = await RunCliAsync(cliDll, "harness", "reject", "--root", harnessRoot, "--proposal", "review-only-1", "--reason", "Discard unverified artifact", "--json");
        Assert.True(dismissedReview.ExitCode == 0, dismissedReview.Stderr + "\n" + dismissedReview.Stdout);
        Assert.True(File.Exists(Path.Combine(propDir, "review-only-1.decision.json")));

        var rejectableEval = new HarnessEvolutionResult("run-reject", HarnessEvolutionOutcome.ValidatedCandidate, v2, v1, 2, 1, 80, 0m, "validated");
        await File.WriteAllTextAsync(Path.Combine(propDir, "prop-reject-1.json"), JsonSerializer.Serialize(new
        {
            proposalId = "prop-reject-1",
            campaignId = "camp-reject-1",
            bundleName = "demo",
            candidate = v1,
            evaluation = rejectableEval,
            delivery = (HarnessDeliveryReceipt?)null,
            createdAtUtc = DateTimeOffset.UtcNow
        }, Json));
        var rejectedValid = await RunCliAsync(cliDll, "harness", "reject", "--root", harnessRoot, "--proposal", "prop-reject-1", "--reason", "Operator declined rollout", "--json");
        Assert.True(rejectedValid.ExitCode == 0, rejectedValid.Stderr + "\n" + rejectedValid.Stdout);
        Assert.True(File.Exists(Path.Combine(propDir, "prop-reject-1.decision.json")));
        var afterReject = await store.GetActiveAsync("demo");
        Assert.NotNull(afterReject);
        Assert.Equal(v2, afterReject!.Version);
        Assert.Equal(2, afterReject.Revision);

        // Rollback atomically reverts to v1.
        var rolled = await RunCliAsync(cliDll, "harness", "rollback", "--root", harnessRoot, "--bundle", "demo", "--reason", "Revert test", "--json");
        Assert.True(rolled.ExitCode == 0, rolled.Stderr + "\n" + rolled.Stdout);
        var afterRollback = await store.GetActiveAsync("demo");
        Assert.NotNull(afterRollback);
        Assert.Equal(v1, afterRollback!.Version);
        Assert.Equal(3, afterRollback.Revision);
    }

    private static async Task SeedFailingSessionAsync(string sessionsDir, string id, string prompt)
    {
        var jsonl = Path.Combine(sessionsDir, id + ".jsonl");
        await using var store = await JsonlAgentStore.OpenAsync(jsonl, id);
        await store.CommitAsync(new(0, StoreRecordKind.UserInput, JsonSerializer.SerializeToElement(prompt)));
        await store.CommitAsync(new(0, StoreRecordKind.ModelResponse, JsonSerializer.SerializeToElement(new { text = "tried" })));
        await store.CommitAsync(new(0, StoreRecordKind.ToolCallStarted, JsonSerializer.SerializeToElement(new { id = "c1", tool = "read_file", mayHaveIrreversibleEffects = false })));
        await store.CommitAsync(new(0, StoreRecordKind.ToolCallCompleted, JsonSerializer.SerializeToElement(new { id = "c1", tool = "read_file", outcome = "Failed", content = "file missing" })));
        await store.CommitAsync(new(0, StoreRecordKind.RunFinished, JsonSerializer.SerializeToElement(new { outcome = "Completed" })));
        using var fb = new JsonlMessageFeedbackStore(JsonlMessageFeedbackStore.PathFor(jsonl));
        await fb.PutAsync(new(2, FeedbackRating.Negative, "tool failed", FeedbackCategory.TaskResult));
    }

    private static string ResolveCliDll()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Dougong.Cli", "bin", "Release", "net11.0", "Dougong.Cli.dll");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("Dougong.Cli.dll (Release) not found.");
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunCliAsync(string cliDll, params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        psi.ArgumentList.Add("exec");
        psi.ArgumentList.Add(cliDll);
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEndAsync();
        var stderr = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return (proc.ExitCode, await stdout, await stderr);
    }
}
