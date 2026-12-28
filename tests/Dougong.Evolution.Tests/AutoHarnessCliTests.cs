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

        static async Task SeedRunJournalAsync(string harnessRootDir, HarnessEvolutionResult ev)
        {
            var dir = Path.Combine(harnessRootDir, "store", "runs", ev.RunId);
            Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(Path.Combine(dir, "journal.json"), JsonSerializer.Serialize(new { result = ev }, Json));
        }

        var validRunId = Guid.NewGuid().ToString("N");
        var eval = new HarnessEvolutionResult(validRunId, HarnessEvolutionOutcome.ValidatedCandidate, v1, v2, 2, 1, 100, 0m, "validated");
        await SeedRunJournalAsync(harnessRoot, eval);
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

        // Non-canonical (hyphenated) GUID RunId, missing journal, and tampered journal MUST all fail closed!
        var hyphenRunId = Guid.NewGuid().ToString("D");
        var hyphenEval = new HarnessEvolutionResult(hyphenRunId, HarnessEvolutionOutcome.ValidatedCandidate, v1, v2, 2, 1, 100, 0m, "validated");
        await File.WriteAllTextAsync(Path.Combine(propDir, "prop-hyphen.json"), JsonSerializer.Serialize(new
        {
            proposalId = "prop-hyphen",
            campaignId = "camp-hyphen",
            bundleName = "demo",
            candidate = v2,
            evaluation = hyphenEval,
            delivery = (HarnessDeliveryReceipt?)null,
            createdAtUtc = DateTimeOffset.UtcNow
        }, Json));
        var hyphenApprove = await RunCliAsync(cliDll, "harness", "approve", "--root", harnessRoot, "--proposal", "prop-hyphen", "--reason", "Try hyphenated RunId bypass");
        Assert.NotEqual(0, hyphenApprove.ExitCode);
        Assert.False(File.Exists(Path.Combine(propDir, "prop-hyphen.decision.json")));

        var missingJournalEval = new HarnessEvolutionResult(Guid.NewGuid().ToString("N"), HarnessEvolutionOutcome.ValidatedCandidate, v1, v2, 2, 1, 100, 0m, "validated");
        await File.WriteAllTextAsync(Path.Combine(propDir, "prop-no-journal.json"), JsonSerializer.Serialize(new
        {
            proposalId = "prop-no-journal",
            campaignId = "camp-no-journal",
            bundleName = "demo",
            candidate = v2,
            evaluation = missingJournalEval,
            delivery = (HarnessDeliveryReceipt?)null,
            createdAtUtc = DateTimeOffset.UtcNow
        }, Json));
        var missingJournalApprove = await RunCliAsync(cliDll, "harness", "approve", "--root", harnessRoot, "--proposal", "prop-no-journal", "--reason", "Try missing journal bypass");
        Assert.NotEqual(0, missingJournalApprove.ExitCode);
        Assert.False(File.Exists(Path.Combine(propDir, "prop-no-journal.decision.json")));

        var tamperedRunId = Guid.NewGuid().ToString("N");
        var recordedRejected = new HarnessEvolutionResult(tamperedRunId, HarnessEvolutionOutcome.ValidationRejected, v1, v2, 2, 1, 100, 0m, "rejected");
        await SeedRunJournalAsync(harnessRoot, recordedRejected);
        var forgedValidated = recordedRejected with { Outcome = HarnessEvolutionOutcome.ValidatedCandidate, Reason = "forged" };
        await File.WriteAllTextAsync(Path.Combine(propDir, "prop-tampered.json"), JsonSerializer.Serialize(new
        {
            proposalId = "prop-tampered",
            campaignId = "camp-tampered",
            bundleName = "demo",
            candidate = v2,
            evaluation = forgedValidated,
            delivery = (HarnessDeliveryReceipt?)null,
            createdAtUtc = DateTimeOffset.UtcNow
        }, Json));
        var tamperedApprove = await RunCliAsync(cliDll, "harness", "approve", "--root", harnessRoot, "--proposal", "prop-tampered", "--reason", "Try tampered journal bypass");
        Assert.NotEqual(0, tamperedApprove.ExitCode);
        Assert.False(File.Exists(Path.Combine(propDir, "prop-tampered.decision.json")));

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

    [Fact]
    public async Task Cli_Harness_InitBundle_EvaluateApp_PromotesReviewArtifact_AndRecoverArchivesInterrupted()
    {
        var cliDll = ResolveCliDll();
        var harnessRoot = Path.Combine(_root, "eval-harness");

        // 1. init-bundle requires --reason and refuses to overwrite once active.
        var noReasonInit = await RunCliAsync(cliDll, "harness", "init-bundle", "--root", harnessRoot, "--bundle", "app-demo");
        Assert.Equal(2, noReasonInit.ExitCode);

        var okInit = await RunCliAsync(cliDll, "harness", "init-bundle", "--root", harnessRoot, "--bundle", "app-demo", "--reason", "Bootstrap clean baseline", "--json");
        Assert.True(okInit.ExitCode == 0, okInit.Stderr + "\n" + okInit.Stdout);

        var dupInit = await RunCliAsync(cliDll, "harness", "init-bundle", "--root", harnessRoot, "--bundle", "app-demo", "--reason", "Try overwrite");
        Assert.Equal(2, dupInit.ExitCode);

        // 2. Build a real agent-plugin.v1 extension whose completion check satisfies plugin_probe.
        var store = new HarnessBundleStore(Path.Combine(harnessRoot, "store"));
        var baseActive = await store.GetActiveAsync("app-demo");
        Assert.NotNull(baseActive);
        var baseBundle = await store.ReadAsync(baseActive!.Version);

        var packagesDir = Path.Combine(harnessRoot, "packages");
        var extRef = await BuildEvalPluginPackageAsync(packagesDir);
        var candBundle = HarnessBundleCompiler.Apply(baseBundle, new HarnessChangeProposal(
            "Add plugin_probe verifier", [],
            [new(HarnessAssetKind.ExecutionExtension, "execution", JsonSerializer.Serialize(extRef, Json))]));
        var candVersion = await store.ImportAsync(candBundle);

        var propDir = Path.Combine(harnessRoot, "proposals");
        Directory.CreateDirectory(propDir);
        var incomplete = new HarnessEvolutionResult("camp-eval-1", HarnessEvolutionOutcome.IncompleteEvaluation, baseActive.Version, candVersion, 0, 1, 10, 0m, "review artifact only");
        await File.WriteAllTextAsync(Path.Combine(propDir, "eval-p1.json"), JsonSerializer.Serialize(new
        {
            proposalId = "eval-p1",
            campaignId = "camp-eval-1",
            bundleName = "app-demo",
            candidate = candVersion,
            evaluation = incomplete,
            delivery = (HarnessDeliveryReceipt?)null,
            createdAtUtc = DateTimeOffset.UtcNow
        }, Json));

        var unverifiedTasksPath = Path.Combine(_root, "eval-tasks-unverified.json");
        await File.WriteAllTextAsync(unverifiedTasksPath, """
            {
              "development": [
                { "id": "d1", "prompt": "Open task 1" },
                { "id": "d2", "prompt": "Open task 2" }
              ],
              "validation": [
                { "id": "v1", "prompt": "Open holdout 1" },
                { "id": "v2", "prompt": "Open holdout 2" }
              ]
            }
            """);

        // 2b. Fail closed when tasks omit independent host business verifiers.
        var missingHostChecks = await RunCliAsync(cliDll, "harness", "evaluate-app",
            "--root", harnessRoot, "--proposal", "eval-p1", "--tasks", unverifiedTasksPath);
        Assert.Equal(2, missingHostChecks.ExitCode);

        // 2c. Fail closed when development and validation splits overlap by prompt text (even with distinct taskIds).
        var overlappingTasksPath = Path.Combine(_root, "eval-tasks-overlap.json");
        await File.WriteAllTextAsync(overlappingTasksPath, """
            {
              "development": [
                { "id": "d1", "prompt": "Shared prompt 1", "expectedSubstring": "EVAL_OK" },
                { "id": "d2", "prompt": "Shared prompt 2", "expectedSubstring": "EVAL_OK" }
              ],
              "validation": [
                { "id": "v-renamed-1", "prompt": "Shared prompt 1", "expectedSubstring": "EVAL_OK" },
                { "id": "v-renamed-2", "prompt": "Fresh holdout", "expectedSubstring": "EVAL_OK" }
              ]
            }
            """);
        var overlapRejected = await RunCliAsync(cliDll, "harness", "evaluate-app",
            "--root", harnessRoot, "--proposal", "eval-p1", "--tasks", overlappingTasksPath);
        Assert.Equal(2, overlapRejected.ExitCode);

        var tasksPath = Path.Combine(_root, "eval-tasks.json");
        await File.WriteAllTextAsync(tasksPath, """
            {
              "development": [
                { "id": "d1", "prompt": "Task dev 1", "expectedSubstring": "EVAL_OK" },
                { "id": "d2", "prompt": "Task dev 2", "expectedRegex": "^EVAL_OK$" }
              ],
              "validation": [
                { "id": "v1", "prompt": "Task holdout 1", "expectedExact": "EVAL_OK" },
                { "id": "v2", "prompt": "Task holdout 2", "checkCommand": "python3 -c \"import os,sys; sys.exit(0 if open(os.environ['DOUGONG_EVAL_OUTPUT_FILE']).read().strip()=='EVAL_OK' else 1)\"" }
              ]
            }
            """);

        // 3. Run evaluate-app against a local SSE endpoint (runs real out-of-process IsolatedHarnessPlugin worker!).
        await using (var sse = SseStubServer.Start("EVAL_OK"))
        {
            var env = new Dictionary<string, string?>
            {
                ["DOUGONG_PROVIDER_BASE"] = sse.BaseUrl,
                ["DOUGONG_PROVIDER_PROTOCOL"] = "openai",
                ["DOUGONG_PROVIDER_MODEL"] = "stub-eval-model",
                ["DOUGONG_PROVIDER_KEY"] = "sk-local-stub"
            };
            var evaluated = await RunCliWithEnvAsync(cliDll, env, "harness", "evaluate-app",
                "--root", harnessRoot, "--proposal", "eval-p1", "--tasks", tasksPath, "--json");
            Assert.True(evaluated.ExitCode == 0, evaluated.Stderr + "\n" + evaluated.Stdout);
            using var doc = JsonDocument.Parse(evaluated.Stdout);
            Assert.Equal("ValidatedCandidate", doc.RootElement.GetProperty("evaluationOutcome").GetString());
            Assert.True(doc.RootElement.GetProperty("activatable").GetBoolean());

            // 3b. A different proposal reusing the exact same holdout prompts (even with renamed IDs & custom --set-id)
            // MUST be blocked by one-time holdout evidence claiming!
            await File.WriteAllTextAsync(Path.Combine(propDir, "eval-p2-reuse.json"), JsonSerializer.Serialize(new
            {
                proposalId = "eval-p2-reuse",
                campaignId = "camp-eval-2",
                bundleName = "app-demo",
                candidate = candVersion,
                evaluation = incomplete,
                delivery = (HarnessDeliveryReceipt?)null,
                createdAtUtc = DateTimeOffset.UtcNow
            }, Json));
            var renamedHoldoutTasks = Path.Combine(_root, "eval-tasks-renamed.json");
            await File.WriteAllTextAsync(renamedHoldoutTasks, """
                {
                  "development": [
                    { "id": "d1", "prompt": "Task dev 1", "expectedSubstring": "EVAL_OK" },
                    { "id": "d2", "prompt": "Task dev 2", "expectedSubstring": "EVAL_OK" }
                  ],
                  "validation": [
                    { "id": "renamed-v1", "prompt": "Task holdout 1", "expectedSubstring": "EVAL_OK" },
                    { "id": "renamed-v2", "prompt": "Task holdout 2", "expectedSubstring": "EVAL_OK" }
                  ]
                }
                """);
            var reused = await RunCliWithEnvAsync(cliDll, env, "harness", "evaluate-app",
                "--root", harnessRoot, "--proposal", "eval-p2-reuse", "--tasks", renamedHoldoutTasks,
                "--set-id", "attempt-bypass-set", "--json");
            Assert.Equal(1, reused.ExitCode);
            using (var reusedDoc = JsonDocument.Parse(reused.Stdout))
            {
                Assert.Equal((int)HarnessEvolutionOutcome.EvaluationSetAlreadyUsed, reusedDoc.RootElement.GetProperty("outcome").GetInt32());
                Assert.Contains("already consumed", reusedDoc.RootElement.GetProperty("reason").GetString(), StringComparison.OrdinalIgnoreCase);
            }

            // 3c. A plugin claiming plugin_probe=true MUST still fail when host business assertion fails.
            await File.WriteAllTextAsync(Path.Combine(propDir, "eval-p3-wrong-output.json"), JsonSerializer.Serialize(new
            {
                proposalId = "eval-p3-wrong-output",
                campaignId = "camp-eval-3",
                bundleName = "app-demo",
                candidate = candVersion,
                evaluation = incomplete,
                delivery = (HarnessDeliveryReceipt?)null,
                createdAtUtc = DateTimeOffset.UtcNow
            }, Json));
            var wrongExpectedTasks = Path.Combine(_root, "eval-tasks-wrong.json");
            await File.WriteAllTextAsync(wrongExpectedTasks, """
                {
                  "development": [
                    { "id": "d1", "prompt": "Task dev wrong 1", "expectedExact": "MUST_NOT_MATCH" },
                    { "id": "d2", "prompt": "Task dev wrong 2", "expectedExact": "MUST_NOT_MATCH" }
                  ],
                  "validation": [
                    { "id": "v-fresh-1", "prompt": "Fresh holdout wrong 1", "expectedExact": "MUST_NOT_MATCH" },
                    { "id": "v-fresh-2", "prompt": "Fresh holdout wrong 2", "expectedExact": "MUST_NOT_MATCH" }
                  ]
                }
                """);
            var rejectedByHostCheck = await RunCliWithEnvAsync(cliDll, env, "harness", "evaluate-app",
                "--root", harnessRoot, "--proposal", "eval-p3-wrong-output", "--tasks", wrongExpectedTasks, "--json");
            Assert.Equal(1, rejectedByHostCheck.ExitCode);
        }

        // 4. Now approve succeeds cleanly through HarnessHostActivationGate!
        var approved = await RunCliAsync(cliDll, "harness", "approve", "--root", harnessRoot, "--proposal", "eval-p1", "--reason", "Holdout paired evaluation passed", "--json");
        Assert.True(approved.ExitCode == 0, approved.Stderr + "\n" + approved.Stdout);
        var nowActive = await store.GetActiveAsync("app-demo");
        Assert.NotNull(nowActive);
        Assert.Equal(candVersion, nowActive!.Version);
        Assert.Equal(2, nowActive.Revision);

        // 4b. Stale-baseline consistency check: a proposal evaluated against v1 (with valid journal) MUST be rejected now that v2 is active!
        var altBundle = HarnessBundleCompiler.Apply(baseBundle, new HarnessChangeProposal(
            "Alternate prompt change on v1", [],
            [new(HarnessAssetKind.SystemPrompt, "main", "Alternate prompt evaluated against stale v1.")]));
        var altVersion = await store.ImportAsync(altBundle);
        var staleRunId = Guid.NewGuid().ToString("N");
        var staleEval = new HarnessEvolutionResult(staleRunId, HarnessEvolutionOutcome.ValidatedCandidate, baseActive.Version, altVersion, 4, 1, 100, 0m, "validated against v1");
        var staleRunDir = Path.Combine(harnessRoot, "store", "runs", staleRunId);
        Directory.CreateDirectory(staleRunDir);
        await File.WriteAllTextAsync(Path.Combine(staleRunDir, "journal.json"), JsonSerializer.Serialize(new { result = staleEval }, Json));
        await File.WriteAllTextAsync(Path.Combine(propDir, "eval-stale.json"), JsonSerializer.Serialize(new
        {
            proposalId = "eval-stale",
            campaignId = "camp-stale",
            bundleName = "app-demo",
            candidate = altVersion,
            evaluation = staleEval,
            delivery = (HarnessDeliveryReceipt?)null,
            createdAtUtc = DateTimeOffset.UtcNow
        }, Json));
        var staleApprove = await RunCliAsync(cliDll, "harness", "approve", "--root", harnessRoot, "--proposal", "eval-stale", "--reason", "Try activating stale v1 candidate", "--json");
        Assert.NotEqual(0, staleApprove.ExitCode);
        Assert.Contains("Active baseline changed", staleApprove.Stdout + staleApprove.Stderr, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(propDir, "eval-stale.decision.json")));
        var stillV2AfterStale = await store.GetActiveAsync("app-demo");
        Assert.Equal(candVersion, stillV2AfterStale!.Version);
        Assert.Equal(2, stillV2AfterStale.Revision);

        // 5. recover archives unfinished cluster claims but refuses completed clusters.
        var stuckDir = Path.Combine(harnessRoot, "clusters", "cl-stuck");
        Directory.CreateDirectory(stuckDir);
        await File.WriteAllTextAsync(Path.Combine(stuckDir, "claim.json"), """{"clusterId":"cl-stuck"}""");

        var doneDir = Path.Combine(harnessRoot, "clusters", "cl-done");
        Directory.CreateDirectory(doneDir);
        await File.WriteAllTextAsync(Path.Combine(doneDir, "claim.json"), """{"clusterId":"cl-done"}""");
        await File.WriteAllTextAsync(Path.Combine(doneDir, "result.json"), """{"stage":"StagedForReview"}""");

        var recOk = await RunCliAsync(cliDll, "harness", "recover", "--root", harnessRoot, "--cluster", "cl-stuck", "--reason", "Reset interrupted claim", "--json");
        Assert.True(recOk.ExitCode == 0, recOk.Stderr + "\n" + recOk.Stdout);
        Assert.False(File.Exists(Path.Combine(stuckDir, "claim.json")));
        Assert.NotEmpty(Directory.GetFiles(stuckDir, "claim.recovered-*.json"));

        var recDenied = await RunCliAsync(cliDll, "harness", "recover", "--root", harnessRoot, "--cluster", "cl-done", "--reason", "Try reset finished");
        Assert.Equal(2, recDenied.ExitCode);
    }

    private async Task<HarnessExtensionReference> BuildEvalPluginPackageAsync(string packagesDir)
    {
        var srcDir = Path.Combine(_root, "eval-plugin-src");
        Directory.CreateDirectory(srcDir);
        var evolutionDll = typeof(IsolatedHarnessPlugin).Assembly.Location;
        var agentDll = typeof(IAgentTool).Assembly.Location;
        await File.WriteAllTextAsync(Path.Combine(srcDir, "EvalProbe.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <IsPackable>false</IsPackable>
                <NuGetAudit>false</NuGetAudit>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="Dougong.Evolution"><HintPath>{evolutionDll}</HintPath><Private>false</Private></Reference>
                <Reference Include="Dougong.Agent"><HintPath>{agentDll}</HintPath><Private>false</Private></Reference>
              </ItemGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(Path.Combine(srcDir, "EvalProbe.cs"), """
            using Dougong.Agent;
            using Dougong.Evolution;

            namespace EvalProbeNs;

            public sealed class EvalProbePlugin : IHarnessAgentPlugin
            {
                public string Name => "EvalProbePlugin";
                public Task<IReadOnlyList<HarnessCheckResult>> EvaluateCompletionAsync(
                    HarnessPluginContext context, AgentRunRequest request, AgentRunOutcome nativeOutcome, string nativeText, CancellationToken ct) =>
                    Task.FromResult<IReadOnlyList<HarnessCheckResult>>(
                        [new HarnessCheckResult("plugin_probe", nativeText.Contains("EVAL_OK", StringComparison.Ordinal), context.SessionId)]);
            }
            """);
        var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = srcDir, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "build", "EvalProbe.csproj", "-c", "Release", "--nologo", "-v", "quiet" }) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        var o = await proc.StandardOutput.ReadToEndAsync();
        var e = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        Assert.True(proc.ExitCode == 0, o + "\n" + e);
        Directory.CreateDirectory(packagesDir);
        return await HarnessExtensionPackages.CreateAsync(
            Path.Combine(srcDir, "bin", "Release", "net11.0"),
            "EvalProbe.dll", ["EvalProbe.dll"], packagesDir,
            HarnessExtensionContracts.AgentPlugin);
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

    private static Task<(int ExitCode, string Stdout, string Stderr)> RunCliAsync(string cliDll, params string[] args) =>
        RunCliWithEnvAsync(cliDll, null, args);

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunCliWithEnvAsync(
        string cliDll, IReadOnlyDictionary<string, string?>? env, params string[] args)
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
        if (env is not null)
        {
            foreach (var kv in env)
                psi.Environment[kv.Key] = kv.Value;
        }
        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEndAsync();
        var stderr = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return (proc.ExitCode, await stdout, await stderr);
    }

    private sealed class SseStubServer : IAsyncDisposable
    {
        private readonly System.Net.Sockets.TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;
        public string BaseUrl { get; }

        private SseStubServer(System.Net.Sockets.TcpListener listener, string replyText)
        {
            _listener = listener;
            var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            BaseUrl = $"http://127.0.0.1:{port}/v1";
            _loop = Task.Run(() => AcceptLoopAsync(replyText));
        }

        public static SseStubServer Start(string replyText)
        {
            var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            l.Start();
            return new SseStubServer(l, replyText);
        }

        private async Task AcceptLoopAsync(string replyText)
        {
            while (!_cts.IsCancellationRequested)
            {
                System.Net.Sockets.TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { break; }
                _ = Task.Run(async () =>
                {
                    using (client)
                    await using (var stream = client.GetStream())
                    using (var reader = new StreamReader(stream, System.Text.Encoding.UTF8, leaveOpen: true))
                    {
                        var contentLen = 0;
                        while (await reader.ReadLineAsync() is { Length: > 0 } line)
                        {
                            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                                int.TryParse(line["Content-Length:".Length..].Trim(), out contentLen);
                        }
                        if (contentLen > 0)
                        {
                            var buf = new char[contentLen];
                            var read = 0;
                            while (read < contentLen)
                            {
                                var n = await reader.ReadAsync(buf.AsMemory(read, contentLen - read));
                                if (n == 0) break;
                                read += n;
                            }
                        }

                        var sseBody =
                            "data: {\"id\":\"chatcmpl-1\",\"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\",\"content\":\"" + replyText + "\"},\"finish_reason\":null}]}\n\n" +
                            "data: {\"id\":\"chatcmpl-1\",\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":12,\"completion_tokens\":4,\"total_tokens\":16}}\n\n" +
                            "data: [DONE]\n\n";
                        var bodyBytes = System.Text.Encoding.UTF8.GetBytes(sseBody);
                        var header = $"HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
                        var headerBytes = System.Text.Encoding.ASCII.GetBytes(header);
                        await stream.WriteAsync(headerBytes);
                        await stream.WriteAsync(bodyBytes);
                        await stream.FlushAsync();
                    }
                });
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            try { await _loop; } catch { }
            _cts.Dispose();
        }
    }
}
