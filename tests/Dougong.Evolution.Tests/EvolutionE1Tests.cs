using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Dougong.Agent;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Tests;

public sealed class EvolutionE1Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dougong-e1-tests-" + Guid.NewGuid().ToString("N"));

    public EvolutionE1Tests() => Directory.CreateDirectory(_root);

    public void Dispose() => OwnedTestDirectory.Delete(_root);

    [Fact]
    public async Task GroundedLlmDiagnoser_RoutesHiddenQualityFailure_AndRejectsFabricatedCitations()
    {
        var records = new[]
        {
            new StoreRecord(1, StoreRecordKind.UserInput, JsonDocument.Parse("""{"text":"Return JSON only with key sk-secret12345678"}""").RootElement.Clone()),
            new StoreRecord(2, StoreRecordKind.ModelResponse, JsonDocument.Parse("""{"text":"Sure! Here is prose instead of JSON."}""").RootElement.Clone())
        };
        var now = DateTimeOffset.UtcNow;
        var feedback = new MessageFeedbackItem(2, FeedbackRating.Negative, "Ignored JSON-only constraint", FeedbackCategory.InstructionFollowing, "v1", now, now);
        var evidence = new HarnessEvidence("sess-1", feedback, records, Complete: true, RequiresReconciliation: false, []);

        // 1. Valid grounded citation routes hidden quality failure to Application.
        var validClient = new FakeDiagnoserClient("""{"route":"Application","reason":"Model ignored JSON-only format constraint","evidenceSequences":[1,2],"failureHypothesis":"Add strict output format guard"}""", 120);
        var validDiagnoser = new GroundedLlmHarnessDiagnoser(validClient);
        var diagnosis = await validDiagnoser.DiagnoseAsync(evidence, CancellationToken.None);
        Assert.Equal(HarnessRoute.Application, diagnosis.Route);
        Assert.Equal([1L, 2L], diagnosis.EvidenceSequences);
        Assert.Contains("Add strict output format guard", diagnosis.Reason);
        Assert.Equal(1, validClient.Calls);
        Assert.DoesNotContain("sk-secret12345678", validClient.LastUserPrompt);

        // 2. Fabricated sequence citation downgrades safely to Investigate.
        var hallucinatingClient = new FakeDiagnoserClient("""{"route":"Application","reason":"Invented evidence","evidenceSequences":[1,999]}""", 120);
        var downgraded = await new GroundedLlmHarnessDiagnoser(hallucinatingClient).DiagnoseAsync(evidence, CancellationToken.None);
        Assert.Equal(HarnessRoute.Investigate, downgraded.Route);
        Assert.Contains("999", downgraded.Reason);

        // 3. Sdk route without build fault is blocked by default policy.
        var sdkClient = new FakeDiagnoserClient("""{"route":"Sdk","reason":"Blame SDK","evidenceSequences":[2]}""", 120);
        var sdkBlocked = await new GroundedLlmHarnessDiagnoser(sdkClient).DiagnoseAsync(evidence, CancellationToken.None);
        Assert.Equal(HarnessRoute.Investigate, sdkBlocked.Route);

        // 4. Token budget exceeded downgrades safely to Investigate.
        var overBudget = await new GroundedLlmHarnessDiagnoser(validClient, new GroundedDiagnoserOptions { MaxTokensPerDiagnosis = 50 })
            .DiagnoseAsync(evidence, CancellationToken.None);
        Assert.Equal(HarnessRoute.Investigate, overBudget.Route);

        // 5. Numeric or undefined enum string routes are rejected fail-closed.
        var numericRouteClient = new FakeDiagnoserClient("""{"route":"999","reason":"Undefined enum","evidenceSequences":[1]}""", 80);
        var numericDowngraded = await new GroundedLlmHarnessDiagnoser(numericRouteClient).DiagnoseAsync(evidence, CancellationToken.None);
        Assert.Equal(HarnessRoute.Investigate, numericDowngraded.Route);

        // 6. Fast-path deterministic cases (e.g. ServiceStability -> Environment) spend zero model calls.
        var envEvidence = evidence with { Feedback = feedback with { Category = FeedbackCategory.ServiceStability } };
        var zeroCallClient = new FakeDiagnoserClient("""{"route":"Application","reason":"unused","evidenceSequences":[1]}""", 10);
        var envDiag = await new GroundedLlmHarnessDiagnoser(zeroCallClient).DiagnoseAsync(envEvidence, CancellationToken.None);
        Assert.Equal(HarnessRoute.Environment, envDiag.Route);
        Assert.Equal(0, zeroCallClient.Calls);
    }

    [Fact]
    public async Task ReflectionLedger_PersistsRedactedLessons_AndBuildsFailureConstraints()
    {
        var ledgerDir = Path.Combine(_root, "reflections");
        var ledger = new HarnessReflectionLedger(ledgerDir);
        await ledger.RecordAsync(new HarnessReflectionEntry(
            "e1", "cluster-a", "camp-1",
            "Retry with token sk-secret12345678 for alice@example.com",
            "PatchRejected", false, "Failed test_math on boundary",
            ["Do not hardcode sk-secret12345678"],
            DateTimeOffset.UtcNow.AddMinutes(-2)));
        await ledger.RecordAsync(new HarnessReflectionEntry(
            "e2", "cluster-a", "camp-2",
            "Use decimal arithmetic",
            "PatchVerified", true, "Passed",
            [],
            DateTimeOffset.UtcNow));

        var reopened = new HarnessReflectionLedger(ledgerDir);
        var list = await reopened.ListAsync("cluster-a");
        Assert.Equal(2, list.Count);
        Assert.DoesNotContain("sk-secret12345678", list[1].Hypothesis);
        Assert.DoesNotContain("alice@example.com", list[1].Hypothesis);

        var lines = await reopened.BuildReflectionLinesAsync("cluster-a");
        Assert.Single(lines);
        Assert.Contains("[PatchRejected]", lines[0]);
        Assert.DoesNotContain("Use decimal arithmetic", lines[0]);

        // High maxEntries (> 50) must clamp safely instead of throwing ArgumentOutOfRangeException.
        var clampedLines = await reopened.BuildReflectionLinesAsync("cluster-a", maxEntries: 60);
        Assert.Single(clampedLines);

        // Corrupted ledger file MUST fail closed and be quarantined (never treated as empty history).
        var corruptFile = Directory.EnumerateFiles(ledgerDir, "*.json").First();
        await File.WriteAllTextAsync(corruptFile, "{corrupted-json");
        var readEx = await Assert.ThrowsAsync<InvalidDataException>(() => reopened.ListAsync("cluster-a"));
        Assert.Contains("quarantined", readEx.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(corruptFile));
        var quarantined = Directory.EnumerateFiles(ledgerDir, "*.corrupt-*").ToArray();
        Assert.Single(quarantined);
        Assert.Equal("{corrupted-json", await File.ReadAllTextAsync(quarantined[0]));

        // Corrupt ledger on RecordAsync also fails closed and quarantines rather than silently wiping history.
        await File.WriteAllTextAsync(corruptFile, "{corrupted-before-write");
        await Assert.ThrowsAsync<InvalidDataException>(() => reopened.RecordAsync(new HarnessReflectionEntry(
            "e3", "cluster-a", "camp-3", "Should not wipe corrupt history", "PatchRejected", false, "fail", [], DateTimeOffset.UtcNow)));
        Assert.False(File.Exists(corruptFile));
        var allQuarantined = Directory.EnumerateFiles(ledgerDir, "*.corrupt-*").ToArray();
        Assert.Equal(2, allQuarantined.Length);
        Assert.Contains(allQuarantined, f => File.ReadAllText(f) == "{corrupted-before-write");
    }

    [Fact]
    public async Task ReflectionLedger_CrossInstanceConcurrentWrites_PreserveAllEntries()
    {
        var ledgerDir = Path.Combine(_root, "concurrent-reflections");
        var ledgerA = new HarnessReflectionLedger(ledgerDir);
        var ledgerB = new HarnessReflectionLedger(ledgerDir);

        var tasks = Enumerable.Range(0, 12).Select(i =>
        {
            var target = i % 2 == 0 ? ledgerA : ledgerB;
            return target.RecordAsync(new HarnessReflectionEntry(
                $"entry-{i}", "shared-scope", $"camp-{i}", $"Hypothesis {i}",
                "PatchRejected", false, $"Failure {i}", [], DateTimeOffset.UtcNow.AddSeconds(i)));
        });
        await Task.WhenAll(tasks);

        var items = await new HarnessReflectionLedger(ledgerDir).ListAsync("shared-scope", maxEntries: 20);
        Assert.Equal(12, items.Count);
        Assert.Equal(12, items.Select(e => e.Id).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void ParetoTournament_EliminatesDominatedAndFailedCandidates_AndSelectsOptimal()
    {
        var candidates = new (string Candidate, HarnessCandidateScore Metrics)[]
        {
            ("failed", new("c1", false, 0.9m, 0.9m, 0.8m, 0.8m, 2, 0m, false, "failed gate")),
            ("dominated", new("c2", true, 0.2m, 0.1m, 1.3m, 1.2m, 30, 0m, false, "slower and larger")),
            ("pareto-fast", new("c3", true, 0.4m, 0.3m, 1.0m, 0.95m, 8, 0m, false, "higher gain and cleaner")),
            ("pareto-tiny", new("c4", true, 0.25m, 0.15m, 0.95m, 0.9m, 4, 0m, false, "smaller but lower gain"))
        };

        var result = HarnessParetoTournament.SelectBest(candidates);
        Assert.Equal("pareto-fast", result.Winner);
        Assert.NotNull(result.WinnerScore);
        Assert.Equal("c3", result.WinnerScore!.CandidateId);
        Assert.True(result.Scores.Single(s => s.CandidateId == "c2").ParetoDominated);
        Assert.False(result.Scores.Single(s => s.CandidateId == "c3").ParetoDominated);
    }

    [Fact]
    public async Task AgenticPatchCampaign_RunTournament_FeedsPriorReflections_AndSelectsSmallerVerifiedPatch()
    {
        var (repo, commit) = await CreatePythonFixtureRepoAsync("agentic-tourn");
        var plan = new SdkPatchValidationPlan(
            repo, commit, ["calc.py"],
            [new("test", "python3", ["test_calc.py"], BaselineExpectedExitCode: 1, CandidateExpectedExitCode: 0, TimeoutSeconds: 30)])
            { RequireObservedImprovement = true };
        var failures = new Dictionary<string, string> { ["test"] = "AssertionError: add(2, 3) returned -1" };

        var ledger = new HarnessReflectionLedger(Path.Combine(_root, "agentic-reflections"));
        var client = new TournamentScriptedClient();
        var campaign = new AgenticPatchCampaign(client, new SdkPatchValidator(Path.Combine(_root, "patches")),
            u => new HarnessResourceUsage((u.InputTokenCount ?? 0) + (u.OutputTokenCount ?? 0), 0m, "USD"));

        var result = await campaign.RunTournamentAsync(
            plan, failures,
            new HarnessTournamentOptions { CandidateCount = 3, TotalMaxTokens = 50_000, DurationPenaltyWeight = 0m },
            ledger,
            new AgenticPatchOptions { MaxTokens = 10_000, MaxToolRounds = 8, RequireWorkspaceVerificationBeforeSubmit = false, ReflectionScopeKey = "calc-scope" });

        Assert.Equal(3, result.Attempts.Count);
        Assert.NotNull(result.Winner);
        Assert.Equal("candidate-3", result.WinnerScore!.CandidateId);
        Assert.Contains("candidate-1", client.SeenUserPrompts[1]);
        Assert.Contains("bad subtraction", client.SeenUserPrompts[1]);
        var stored = await ledger.ListAsync("calc-scope");
        Assert.Equal(3, stored.Count);
    }

    [Fact]
    public async Task MetaHarnessCampaign_RunTournament_EvaluatesHoldoutExactlyOnceOnDevWinner()
    {
        var (repo, commit) = await CreatePythonFixtureRepoAsync("meta-tourn");
        var patchPlan = new SdkPatchValidationPlan(
            repo, commit, ["calc.py"],
            [new("test", "python3", ["test_calc.py"], BaselineExpectedExitCode: 1, CandidateExpectedExitCode: 0, TimeoutSeconds: 30)])
            { RequireObservedImprovement = true };
        var failures = new Dictionary<string, string> { ["test"] = "AssertionError: add(2, 3) returned -1" };

        var behaviorPlan = new MetaBehaviorPlan(
            "meta-tourn-holdout-1",
            [new HarnessEvaluationTask("dev-1", "add 2 and 3")],
            [new HarnessEvaluationTask("val-1", "add 4 and 5")]);
        var evaluator = new CountingMetaEvaluator();
        var ledger = new HarnessReflectionLedger(Path.Combine(_root, "meta-reflections"));
        var client = new TournamentScriptedClient();
        var meta = new MetaHarnessCampaign(
            Path.Combine(_root, "meta-root"),
            client,
            u => new HarnessResourceUsage((u.InputTokenCount ?? 0) + (u.OutputTokenCount ?? 0), 0m, "USD"));

        var result = await meta.RunTournamentAsync(
            "meta-e1",
            patchPlan,
            failures,
            new HarnessTournamentOptions { CandidateCount = 3, TotalMaxTokens = 50_000 },
            ledger,
            behaviorPlan,
            evaluator,
            new AgenticPatchOptions { MaxTokens = 10_000, MaxToolRounds = 8, RequireWorkspaceVerificationBeforeSubmit = false },
            new LocalMetaDraftDelivery(Path.Combine(_root, "meta-delivery")));

        Assert.Equal("Delivered", result.Stage);
        Assert.NotNull(result.Winner);
        Assert.Equal("meta-e1-c3", result.WinnerScore!.CandidateId);
        // Holdout must be evaluated strictly once (baseline + candidate for the selected dev winner only).
        Assert.Equal(1, evaluator.HoldoutBaselineCalls);
        Assert.Equal(1, evaluator.HoldoutCandidateCalls);
    }

    private async Task<(string Repo, string Commit)> CreatePythonFixtureRepoAsync(string name)
    {
        var repo = Path.Combine(_root, name);
        Directory.CreateDirectory(repo);
        await File.WriteAllTextAsync(Path.Combine(repo, "calc.py"), "def add(a, b):\n    return a - b\n");
        await File.WriteAllTextAsync(Path.Combine(repo, "test_calc.py"), "import calc\nassert calc.add(2, 3) == 5\n");
        await GitAsync(repo, "init");
        await GitAsync(repo, "config", "user.email", "test@example.com");
        await GitAsync(repo, "config", "user.name", "Test");
        await GitAsync(repo, "add", ".");
        await GitAsync(repo, "commit", "-m", "init");
        var commit = (await GitAsync(repo, "rev-parse", "HEAD")).Trim();
        return (repo, commit);
    }

    private static async Task<string> GitAsync(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = await p.StandardOutput.ReadToEndAsync();
        var stderr = await p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git failed: {stderr}");
        return stdout;
    }

    private sealed class FakeDiagnoserClient(string reply, long tokens) : IChatClient
    {
        public int Calls { get; private set; }
        public string LastUserPrompt { get; private set; } = "";

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            LastUserPrompt = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? "";
            var resp = new ChatResponse(new ChatMessage(ChatRole.Assistant, reply))
            {
                Usage = new UsageDetails { InputTokenCount = tokens / 2, OutputTokenCount = tokens - (tokens / 2), TotalTokenCount = tokens }
            };
            return Task.FromResult(resp);
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class TournamentScriptedClient : IChatClient
    {
        private int _attempt;
        public List<string> SeenUserPrompts { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            var list = messages.ToList();
            var toolResults = list.SelectMany(m => m.Contents.OfType<FunctionResultContent>()).Count();
            if (toolResults == 0)
            {
                _attempt++;
                SeenUserPrompts.Add(list.First(m => m.Role == ChatRole.User).Text ?? "");
                var replacement = _attempt switch
                {
                    1 => "    return a * b", // fails test
                    2 => "    # verbose candidate 2\n    total = a + b\n    return total", // passes, more diff lines
                    _ => "    return a + b" // passes, minimal 1-line diff
                };
                var args = new Dictionary<string, object?>
                {
                    ["path"] = "calc.py",
                    ["before"] = "    return a - b",
                    ["after"] = replacement
                };
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent($"c{_attempt}-edit", "edit_file", args)]);
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(new UsageDetails { InputTokenCount = 40, OutputTokenCount = 20, TotalTokenCount = 60 })])
                { FinishReason = ChatFinishReason.ToolCalls };
                yield break;
            }

            if (toolResults == 1)
            {
                var hyp = _attempt switch
                {
                    1 => "Try bad subtraction replacement with multiplication",
                    2 => "Verbose addition with intermediate variable",
                    _ => "Direct minimal addition fix"
                };
                var args = new Dictionary<string, object?>
                {
                    ["hypothesis"] = hyp,
                    ["evidenceIds"] = new[] { "test" }
                };
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent($"c{_attempt}-sub", "submit_patch", args)]);
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(new UsageDetails { InputTokenCount = 40, OutputTokenCount = 20, TotalTokenCount = 60 })])
                { FinishReason = ChatFinishReason.ToolCalls };
                yield break;
            }

            yield return new ChatResponseUpdate(ChatRole.Assistant, [new TextContent("done"), new UsageContent(new UsageDetails { InputTokenCount = 10, OutputTokenCount = 5, TotalTokenCount = 15 })])
            { FinishReason = ChatFinishReason.Stop };
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class CountingMetaEvaluator : IMetaBehaviorEvaluator
    {
        public int HoldoutBaselineCalls { get; private set; }
        public int HoldoutCandidateCalls { get; private set; }

        public async Task<MetaBehaviorEvaluationResult> EvaluateAsync(MetaBehaviorEvaluationRequest request, CancellationToken ct)
        {
            if (request.Phase == "validation")
            {
                if (request.Side == "baseline") HoldoutBaselineCalls++;
                else HoldoutCandidateCalls++;
            }

            var src = await File.ReadAllTextAsync(Path.Combine(request.WorkspaceDirectory, "calc.py"), ct);
            var passed = request.Side == "candidate" && src.Contains("a + b", StringComparison.Ordinal);
            var isVerbose = src.Contains("verbose candidate 2", StringComparison.Ordinal);
            var quality = passed ? (isVerbose ? 0.80m : 1.00m) : 0.00m;
            var elapsed = isVerbose ? 1.2m : 1.0m;
            var tokens = isVerbose ? 110L : 95L;
            var evals = request.Tasks.Select(t => new HarnessTaskEvaluation(
                true, passed, [new HarnessCheckResult("math", passed, "calc")],
                new HarnessTaskMetrics(quality, elapsed, new HarnessResourceUsage(tokens, 0m, "USD")),
                passed ? "ok" : "fail",
                t.Id)).ToArray();
            return new MetaBehaviorEvaluationResult(evals);
        }
    }

    [Fact]
    public void Redaction_StripsGitHubPat_VendorTokens_AndBasicAuthUrls()
    {
        var raw = "ghp_1234567890abcdefghijABCDEF github_pat_11ABCDEF_1234567890abcdefghij " +
                  "hf_abcdefghijklmnopqrstuvwxyz1234 tp-abcdefghijklmnopqrstuvwxyz123456 " +
                  "https://deploy:SuperSecret123@registry.internal.local/v2/pkg";
        var redacted = HarnessEvidenceRedaction.Redact(raw);
        Assert.DoesNotContain("ghp_123456", redacted);
        Assert.DoesNotContain("github_pat_", redacted);
        Assert.DoesNotContain("hf_abcdef", redacted);
        Assert.DoesNotContain("tp-abcdef", redacted);
        Assert.DoesNotContain("SuperSecret123", redacted);
    }

    [Fact]
    public async Task GitHubDraftDelivery_EnsureAncestralLineage_SupportsAdvancedRemoteAndBlocksDivergence()
    {
        var remoteBare = Path.Combine(_root, "remote.git");
        var workRepo = Path.Combine(_root, "work");
        var checkoutRepo = Path.Combine(_root, "checkout");
        Directory.CreateDirectory(remoteBare);
        Directory.CreateDirectory(workRepo);

        static async Task<string> GitAsync(string cwd, params string[] args)
        {
            var psi = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var o = await p.StandardOutput.ReadToEndAsync();
            var e = await p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            Assert.True(p.ExitCode == 0, $"git {string.Join(' ', args)} failed: {o}\n{e}");
            return o.Trim();
        }

        await GitAsync(remoteBare, "init", "--bare", "-b", "main");
        await GitAsync(workRepo, "init", "-b", "main");
        await GitAsync(workRepo, "config", "user.email", "test@example.invalid");
        await GitAsync(workRepo, "config", "user.name", "Test");

        await File.WriteAllTextAsync(Path.Combine(workRepo, "a.txt"), "v1\n");
        await GitAsync(workRepo, "add", ".");
        await GitAsync(workRepo, "-c", "commit.gpgsign=false", "commit", "-m", "c1");
        var c1 = await GitAsync(workRepo, "rev-parse", "HEAD");
        await GitAsync(workRepo, "push", remoteBare, "HEAD:refs/heads/main");

        // Clone checkout at c1 (simulating pinned campaign base commit before remote main advances).
        await GitAsync(_root, "clone", "--quiet", workRepo, checkoutRepo);

        // Advance remote main to c2.
        await File.WriteAllTextAsync(Path.Combine(workRepo, "a.txt"), "v2\n");
        await GitAsync(workRepo, "add", ".");
        await GitAsync(workRepo, "-c", "commit.gpgsign=false", "commit", "-m", "c2");
        var c2 = await GitAsync(workRepo, "rev-parse", "HEAD");
        await GitAsync(workRepo, "push", remoteBare, "HEAD:refs/heads/main");

        // 1. Pinned c1 is ancestor of advanced remote c2 -> must succeed after fetching main!
        await GitHubDraftDelivery.EnsureAncestralLineageAsync(checkoutRepo, remoteBare, "main", c1, c2, CancellationToken.None);

        // 2. Local c2 is ahead of older remote c1 -> must also succeed!
        await GitHubDraftDelivery.EnsureAncestralLineageAsync(checkoutRepo, remoteBare, "main", c2, c1, CancellationToken.None);

        // 3. Create divergent commit d1 parented on c1 (diverged from c2) -> must reject!
        await GitAsync(checkoutRepo, "checkout", "--detach", "--quiet", c1);
        await File.WriteAllTextAsync(Path.Combine(checkoutRepo, "b.txt"), "diverged\n");
        await GitAsync(checkoutRepo, "add", ".");
        await GitAsync(checkoutRepo, "-c", "commit.gpgsign=false", "commit", "-m", "d1");
        var d1 = await GitAsync(checkoutRepo, "rev-parse", "HEAD");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            GitHubDraftDelivery.EnsureAncestralLineageAsync(checkoutRepo, remoteBare, "main", d1, c2, CancellationToken.None));
    }

    [Fact]
    public async Task EvolutionEngine_RejectsOverlappingPromptsBetweenDevelopmentAndValidationSplits()
    {
        var store = new HarnessBundleStore(Path.Combine(_root, "overlap-store"));
        var baseBundle = new HarnessBundle("overlap-demo", [
            new(HarnessAssetKind.SystemPrompt, "main", "v1"),
            new(HarnessAssetKind.ContextPolicy, "context", JsonSerializer.Serialize(new HarnessContextPolicy(64_000, 4096))),
            new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy([]))),
            new(HarnessAssetKind.CompletionCheck, "checks", JsonSerializer.Serialize(new HarnessCompletionPolicy(["c1"])))
        ]);
        var v1 = await store.ImportAsync(baseBundle);
        await store.ActivateAsync(v1, 0, "seed");

        var engine = new HarnessEvolutionEngine(store, new StubOptimizer(), new StubEvaluator());
        var overlappingPlan = new HarnessEvolutionPlan(
            "overlap-demo",
            "overlap-set",
            "stub-eval",
            [new("d1", "Same prompt A"), new("d2", "Same prompt B")],
            [new("v1-renamed", "  Same prompt A\r\n"), new("v2-renamed", "Distinct prompt C")])
        {
            MaximumRounds = 1,
            Repeats = 1,
            MaximumTaskExecutions = 20,
            MaximumCampaignTokens = 10_000,
            MaximumCampaignCost = null,
            Currency = "USD"
        };

        await Assert.ThrowsAsync<ArgumentException>(() => engine.RunAsync(overlappingPlan));
    }

    private sealed class StubOptimizer : IHarnessBundleOptimizer
    {
        public Task<HarnessOptimizationProposal> ProposeAsync(HarnessOptimizationRequest request, CancellationToken cancellationToken) =>
            throw new NotImplementedException();
    }

    private sealed class StubEvaluator : IHarnessBundleEvaluator
    {
        public Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest request, CancellationToken cancellationToken) =>
            throw new NotImplementedException();
    }
}
