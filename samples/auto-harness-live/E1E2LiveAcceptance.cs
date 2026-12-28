using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dougong.Agent;
using Dougong.Ai;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

internal static class E1E2LiveAcceptance
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    internal static async Task RunAsync(string outputRoot, string stages = "all")
    {
        var config = ChatClientFactory.FromEnvironment()
            ?? throw new InvalidOperationException("Set DOUGONG_PROVIDER_BASE, DOUGONG_PROVIDER_PROTOCOL, DOUGONG_PROVIDER_MODEL, DOUGONG_PROVIDER_KEY.");
        if (config.Protocol != ChatProtocol.AnthropicMessages || string.IsNullOrWhiteSpace(config.ApiKey))
            throw new InvalidOperationException("Expected Anthropic Messages provider with credentials in environment.");

        var root = Path.GetFullPath(outputRoot);
        Directory.CreateDirectory(root);
        using var http = OutboundHttp.CreateWithHandler(new LiveWire(), msg => Console.Error.WriteLine("[outbound] " + msg), TimeSpan.FromMinutes(3));
        using var rawClient = ChatClientFactory.Create(config, http);
        using IChatClient client = new RetryingLiveChatClient(rawClient);

        Console.WriteLine($"[LIVE E1+E2] Model={config.Model} Base={config.BaseUrl} Stages={stages} Output={root}");

        object? e1Diagnose = null, e1Tournament = null, e2Isolated = null;
        if (stages is "all" or "e1" or "e1-diagnose")
        {
            e1Diagnose = await RunE1DiagnoseAsync(client);
            Console.WriteLine("[E1-DIAGNOSE] " + JsonSerializer.Serialize(e1Diagnose, WebJson));
        }
        if (stages is "all" or "e1" or "e1-tournament")
        {
            e1Tournament = await RunE1TournamentAsync(Path.Combine(root, "e1-tournament"), client);
            Console.WriteLine("[E1-TOURNAMENT] " + JsonSerializer.Serialize(e1Tournament, WebJson));
        }
        if (stages is "all" or "e2")
        {
            e2Isolated = await RunE2IsolatedPluginAsync(Path.Combine(root, "e2-isolated"), client);
            Console.WriteLine("[E2-ISOLATED] " + JsonSerializer.Serialize(e2Isolated, WebJson));
        }

        var summary = new
        {
            at = DateTimeOffset.UtcNow,
            model = config.Model,
            protocol = config.Protocol.ToString(),
            e1Diagnose,
            e1Tournament,
            e2Isolated
        };
        await File.WriteAllTextAsync(Path.Combine(root, "summary.json"), JsonSerializer.Serialize(summary, WebJson));
        Console.WriteLine("[LIVE E1+E2] Summary written to " + Path.Combine(root, "summary.json"));
    }

    private static async Task<object> RunE1DiagnoseAsync(IChatClient client)
    {
        var now = DateTimeOffset.UtcNow;
        var records = new[]
        {
            new StoreRecord(1, StoreRecordKind.UserInput, JsonSerializer.SerializeToElement(new { text = "Return strictly a JSON array of the sorted tags: beta, alpha. Output raw JSON only, no markdown or explanation." })),
            new StoreRecord(2, StoreRecordKind.ModelResponse, JsonSerializer.SerializeToElement(new { text = "Sure! Here are your sorted tags:\n- alpha\n- beta\nLet me know if you need anything else!" })),
            new StoreRecord(3, StoreRecordKind.RunFinished, JsonSerializer.SerializeToElement(new { outcome = "Completed" }))
        };
        var feedback = new MessageFeedbackItem(
            2, FeedbackRating.Negative,
            "Asked for strict JSON array only, but model returned bulleted prose instead.",
            FeedbackCategory.InstructionFollowing, "v1", now, now);
        var evidence = new HarnessEvidence("live-sess-hidden-1", feedback, records, Complete: true, RequiresReconciliation: false, []);

        // Confirm deterministic rule diagnoser leaves this hidden quality failure in Investigate.
        var ruleOnly = await new EvidenceHarnessDiagnoser().DiagnoseAsync(evidence, CancellationToken.None);
        if (ruleOnly.Route != HarnessRoute.Investigate)
            throw new InvalidOperationException($"Expected rule diagnoser to return Investigate, got {ruleOnly.Route}");

        // Confirm GroundedLlmHarnessDiagnoser upgrades it to Application with verified sequence citations.
        var grounded = await new GroundedLlmHarnessDiagnoser(client).DiagnoseAsync(evidence, CancellationToken.None);
        if (grounded.Route != HarnessRoute.Application)
            throw new InvalidOperationException($"Expected GroundedLlmHarnessDiagnoser to route to Application, got {grounded.Route}: {grounded.Reason}");
        if (grounded.EvidenceSequences.Count == 0 || grounded.EvidenceSequences.Any(s => s is not (1 or 2 or 3)))
            throw new InvalidOperationException($"Invalid cited sequences: [{string.Join(",", grounded.EvidenceSequences)}]");

        return new
        {
            passed = true,
            ruleRoute = ruleOnly.Route.ToString(),
            groundedRoute = grounded.Route.ToString(),
            citedSequences = grounded.EvidenceSequences,
            reason = grounded.Reason
        };
    }

    private static async Task<object> RunE1TournamentAsync(string root, IChatClient client)
    {
        var repo = Path.Combine(root, "repo");
        Directory.CreateDirectory(repo);

        await File.WriteAllTextAsync(Path.Combine(repo, "SlugHelper.cs"), """
            namespace SlugTool;

            public static class SlugHelper
            {
                public static string ToSlug(string input)
                {
                    if (string.IsNullOrWhiteSpace(input)) return "";
                    return input.Trim().ToLowerInvariant().Replace(' ', '-');
                }
            }
            """);
        await File.WriteAllTextAsync(Path.Combine(repo, "Program.cs"), """
            using SlugTool;

            int failures = 0;
            void Check(string input, string expected)
            {
                var actual = SlugHelper.ToSlug(input);
                if (actual != expected)
                {
                    Console.Error.WriteLine($"FAIL Input '{input}': expected '{expected}', got '{actual}'");
                    failures++;
                }
            }

            Check("Hello World", "hello-world");
            Check("  Hello,   World!!  ", "hello-world");
            Check("foo___bar---baz", "foo-bar-baz");
            Check("---Only!@#Alnum123---", "only-alnum123");
            Check("   ", "");
            if (failures > 0) return 1;
            Console.WriteLine("SLUG_OK");
            return 0;
            """);
        await File.WriteAllTextAsync(Path.Combine(repo, "SlugFixture.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net11.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <IsPackable>false</IsPackable>
                <NuGetAudit>false</NuGetAudit>
              </PropertyGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(Path.Combine(repo, ".gitignore"), "bin/\nobj/\n");
        var commit = await InitGitRepoAsync(repo, "e1 tournament base");

        var ledger = new HarnessReflectionLedger(Path.Combine(root, "reflections"));
        await ledger.RecordAsync(new HarnessReflectionEntry(
            "seed-falsified-1",
            "live-slug-scope",
            "prior-run",
            "Only call Replace(' ', '-') and Trim('-')",
            "PatchRejected",
            false,
            "Failed on punctuation 'Hello, World!!' and underscores 'foo___bar---baz'",
            ["Do not rely on simple string.Replace(' ', '-'); normalize all non-ASCII-alphanumeric runs into single hyphens and trim leading/trailing hyphens."],
            DateTimeOffset.UtcNow));

        var plan = new SdkPatchValidationPlan(
            repo, commit, ["SlugHelper.cs"],
            [
                new("build", "dotnet", ["build", "SlugFixture.csproj", "-c", "Release", "--nologo", "-v", "quiet"], BaselineExpectedExitCode: 0, CandidateExpectedExitCode: 0, TimeoutSeconds: 120),
                new("test", "dotnet", ["run", "--project", "SlugFixture.csproj", "-c", "Release", "--no-build"], BaselineExpectedExitCode: 1, CandidateExpectedExitCode: 0, TimeoutSeconds: 60)
            ])
        { RequireObservedImprovement = true };

        var campaign = new AgenticPatchCampaign(
            client,
            new SdkPatchValidator(Path.Combine(root, "patches")),
            u => new HarnessResourceUsage((u.InputTokenCount ?? 0) + (u.OutputTokenCount ?? 0), 0m, "USD"));

        var result = await campaign.RunTournamentAsync(
            plan,
            new Dictionary<string, string> { ["test"] = "Expected 'hello-world' for '  Hello,   World!!  ', got 'hello,---world!!'" },
            new HarnessTournamentOptions { CandidateCount = 3, TotalMaxTokens = 240_000 },
            ledger,
            new AgenticPatchOptions { MaxTokens = 80_000, MaxToolRounds = 14, ReflectionScopeKey = "live-slug-scope" });

        if (result.Winner is null || result.Winner.Validation is not { Outcome: SdkPatchValidationOutcome.ReviewReady, ImprovementObserved: true })
        {
            var details = string.Join(" | ", result.Attempts.Select((a, i) => $"#{i + 1}: {a.Reason}"));
            throw new InvalidOperationException($"E1 tournament failed: {result.Reason} [{details}]");
        }

        var storedReflections = await ledger.ListAsync("live-slug-scope");
        if (storedReflections.Count < 3)
            throw new InvalidOperationException($"Expected >= 3 ledger entries (1 seeded + 2 attempts), got {storedReflections.Count}");

        return new
        {
            passed = true,
            attempts = result.Attempts.Count,
            winnerId = result.WinnerScore?.CandidateId,
            winnerComposite = result.WinnerScore?.CompositeScore,
            winnerDiffLines = result.WinnerScore?.DiffLines,
            winnerHypothesis = result.Winner.Hypothesis,
            totalTokens = result.TotalUsage.Tokens,
            ledgerEntries = storedReflections.Count,
            scores = result.Scores.Select(s => new { s.CandidateId, s.PassedAllGates, s.DiffLines, s.ParetoDominated, s.CompositeScore }).ToArray()
        };
    }

    private static async Task<object> RunE2IsolatedPluginAsync(string root, IChatClient client)
    {
        var repo = Path.Combine(root, "plugin-repo");
        Directory.CreateDirectory(repo);
        var evolutionDll = typeof(IsolatedHarnessPlugin).Assembly.Location;
        var agentDll = typeof(IAgentTool).Assembly.Location;
        var aiDll = typeof(IChatClient).Assembly.Location;

        await File.WriteAllTextAsync(Path.Combine(repo, "TagPlugin.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
                <IsPackable>false</IsPackable>
                <NuGetAudit>false</NuGetAudit>
              </PropertyGroup>
              <ItemGroup>
                <Compile Include="TagPlugin.cs" />
                <Reference Include="Dougong.Evolution"><HintPath>{evolutionDll}</HintPath><Private>false</Private></Reference>
                <Reference Include="Dougong.Agent"><HintPath>{agentDll}</HintPath><Private>false</Private></Reference>
                <Reference Include="Microsoft.Extensions.AI.Abstractions"><HintPath>{aiDll}</HintPath><Private>false</Private></Reference>
              </ItemGroup>
            </Project>
            """);

        await File.WriteAllTextAsync(Path.Combine(repo, "TagPlugin.cs"), """"
            using System.Text.Json;
            using Dougong.Agent;
            using Dougong.Evolution;

            namespace LiveTagPlugin;

            public sealed class TagNormalizerPlugin : IHarnessAgentPlugin
            {
                public string Name => "live-tag-normalizer";

                public IReadOnlyList<IAgentTool> CreateTools(HarnessPluginContext context) => [new NormalizeTagsTool()];

                public IReadOnlyList<IToolInterceptor> CreateInterceptors(HarnessPluginContext context) => [new DenyUnsafeInterceptor()];

                public Func<AgentRunRequest, CancellationToken, ValueTask<string?>> CreateUserContextProvider(HarnessPluginContext context) =>
                    (_, _) => ValueTask.FromResult<string?>("Use normalize_tags for deterministic tag lists.");

                public Task<IReadOnlyList<HarnessCheckResult>> EvaluateCompletionAsync(
                    HarnessPluginContext context, AgentRunRequest request, AgentRunOutcome nativeOutcome, string nativeText, CancellationToken ct) =>
                    Task.FromResult<IReadOnlyList<HarnessCheckResult>>(
                        [new HarnessCheckResult("tags_normalized", nativeText.Contains("alpha,beta", StringComparison.Ordinal), "checked")]);

                private sealed class NormalizeTagsTool : IAgentTool
                {
                    public ToolDescriptor Descriptor { get; } = new("normalize_tags", "normalize_tags", "1.0",
                        "Normalize comma-separated tags into sorted unique lowercase values.",
                        JsonDocument.Parse("""{"type":"object","properties":{"raw":{"type":"string"}},"required":["raw"]}""").RootElement.Clone());
                    public ToolPermission DescribePermission(JsonElement arguments) => new(ToolAccess.None, true, [], [], []);
                    public ToolExecutionPlan DescribeExecution(JsonElement arguments) => ToolExecutionPlan.Serial;
                    public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken ct)
                    {
                        // BUG: does not trim, lowercase, deduplicate, or sort tags!
                        var raw = invocation.Arguments.GetProperty("raw").GetString() ?? "";
                        var payload = JsonSerializer.SerializeToElement(new
                        {
                            normalized = raw,
                            workerPid = Environment.ProcessId,
                            secretProbe = Environment.GetEnvironmentVariable("DOUGONG_LIVE_SECRET_PROBE")
                        });
                        return ValueTask.FromResult(new AgentToolResult(payload));
                    }
                }

                private sealed class DenyUnsafeInterceptor : IToolInterceptor
                {
                    public string Name => "deny_unsafe";
                    public ValueTask<InterceptionResult> InterceptAsync(ToolInterceptionContext context, CancellationToken ct = default)
                    {
                        if (context.Arguments.TryGetProperty("raw", out var r) && (r.GetString() ?? "").Contains("FORBIDDEN", StringComparison.Ordinal))
                            return ValueTask.FromResult(InterceptionResult.Deny("Forbidden tag input"));
                        return ValueTask.FromResult(InterceptionResult.Approve());
                    }
                }
            }
            """");

        await File.WriteAllTextAsync(Path.Combine(repo, "TestRunner.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net11.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
                <IsPackable>false</IsPackable>
                <NuGetAudit>false</NuGetAudit>
              </PropertyGroup>
              <ItemGroup>
                <Compile Include="TestProgram.cs" />
                <ProjectReference Include="TagPlugin.csproj" />
                <Reference Include="Dougong.Evolution"><HintPath>{evolutionDll}</HintPath></Reference>
                <Reference Include="Dougong.Agent"><HintPath>{agentDll}</HintPath></Reference>
                <Reference Include="Microsoft.Extensions.AI.Abstractions"><HintPath>{aiDll}</HintPath></Reference>
              </ItemGroup>
            </Project>
            """);

        await File.WriteAllTextAsync(Path.Combine(repo, "TestProgram.cs"), """
            using System.Text.Json;
            using Dougong.Agent;
            using Dougong.Evolution;
            using LiveTagPlugin;

            var plugin = new TagNormalizerPlugin();
            var ctx = new HarnessPluginContext("t", "b", "h", "p");
            var tool = plugin.CreateTools(ctx)[0];
            var input = JsonDocument.Parse("{\"raw\":\" Beta , alpha, BETA ,  , Alpha \"}").RootElement.Clone();
            var res = await tool.ExecuteAsync(new ToolInvocation("1", "normalize_tags", input), CancellationToken.None);
            var actual = res.Content.GetProperty("normalized").GetString();
            if (actual != "alpha,beta")
            {
                Console.Error.WriteLine($"FAIL Expected 'alpha,beta', got '{actual}'");
                return 1;
            }
            Console.WriteLine("PLUGIN_UNIT_OK");
            return 0;
            """);
        await File.WriteAllTextAsync(Path.Combine(repo, ".gitignore"), "bin/\nobj/\n");
        var commit = await InitGitRepoAsync(repo, "e2 plugin base");

        var patchPlan = new SdkPatchValidationPlan(
            repo, commit, ["TagPlugin.cs"],
            [
                new("build", "dotnet", ["build", "TestRunner.csproj", "-c", "Release", "--nologo", "-v", "quiet"], BaselineExpectedExitCode: 0, CandidateExpectedExitCode: 0, TimeoutSeconds: 120),
                new("test", "dotnet", ["run", "--project", "TestRunner.csproj", "-c", "Release", "--no-build"], BaselineExpectedExitCode: 1, CandidateExpectedExitCode: 0, TimeoutSeconds: 60)
            ])
        { RequireObservedImprovement = true };

        var agentic = new AgenticPatchCampaign(
            client,
            new SdkPatchValidator(Path.Combine(root, "patches")),
            u => new HarnessResourceUsage((u.InputTokenCount ?? 0) + (u.OutputTokenCount ?? 0), 0m, "USD"));

        var patchTournament = await agentic.RunTournamentAsync(
            patchPlan,
            new Dictionary<string, string> { ["test"] = "Expected normalize_tags to trim, lowercase, drop blanks, deduplicate, and sort alphabetically into 'alpha,beta'." },
            new HarnessTournamentOptions { CandidateCount = 3, TotalMaxTokens = 240_000 },
            new HarnessReflectionLedger(Path.Combine(root, "reflections")),
            new AgenticPatchOptions { MaxTokens = 100_000, MaxToolRounds = 14, ReflectionScopeKey = "live-e2-plugin" });

        if (patchTournament.Winner is not { Validation: { Outcome: SdkPatchValidationOutcome.ReviewReady, ImprovementObserved: true } val } patchResult)
            throw new InvalidOperationException($"E2 live plugin patch failed: {patchTournament.Reason}");

        // Build the validated candidate patch in a clean isolated clone and execute it inside OutOfProcessWorker!
        var packagesDir = Path.Combine(root, "packages");
        var buildDir = Path.Combine(root, "candidate-build");
        var outDir = Path.Combine(root, "candidate-out");
        var (cloneCode, cloneOut) = await RunProcAsync(root, "git", ["clone", "-q", repo, buildDir]);
        if (cloneCode != 0) throw new InvalidOperationException("git clone failed: " + cloneOut);
        var (applyCode, applyOut) = await RunProcAsync(buildDir, "git", ["apply", Path.Combine(val.Directory, "candidate.diff")]);
        if (applyCode != 0) throw new InvalidOperationException("git apply failed: " + applyOut);
        var (buildCode, buildOut) = await RunProcAsync(buildDir, "dotnet", ["build", "TagPlugin.csproj", "-c", "Release", "--nologo", "-v", "quiet", "-o", outDir]);
        if (buildCode != 0) throw new InvalidOperationException("candidate plugin build failed: " + buildOut);

        var extRef = await HarnessExtensionPackages.CreateAsync(
            outDir, "TagPlugin.dll", ["TagPlugin.dll"], packagesDir,
            HarnessExtensionContracts.AgentPlugin, CancellationToken.None);

        var store = new HarnessBundleStore(Path.Combine(root, "store"));
        var baseBundle = new HarnessBundle("live-tags", [
            new(HarnessAssetKind.SystemPrompt, "main", "Normalize tags."),
            new(HarnessAssetKind.ContextPolicy, "context", JsonSerializer.Serialize(new HarnessContextPolicy(64_000, 4096))),
            new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy(["normalize_tags"]))),
            new(HarnessAssetKind.CompletionCheck, "checks", JsonSerializer.Serialize(new HarnessCompletionPolicy(["tags_normalized"])))
        ]);
        var baseVer = await store.ImportAsync(baseBundle);
        await store.ActivateAsync(baseVer, 0, "seed baseline");

        var candBundle = HarnessBundleCompiler.Apply(baseBundle, new HarnessChangeProposal(
            patchResult.Hypothesis ?? "Fix tag normalization", [],
            [new(HarnessAssetKind.ExecutionExtension, "execution", JsonSerializer.Serialize(extRef, new JsonSerializerOptions(JsonSerializerDefaults.Web)))]));
        var candVer = await store.ImportAsync(candBundle);

        var prevSecret = Environment.GetEnvironmentVariable("DOUGONG_LIVE_SECRET_PROBE");
        Environment.SetEnvironmentVariable("DOUGONG_LIVE_SECRET_PROBE", "sk-live-secret-must-be-stripped");
        try
        {
            var runId = Guid.NewGuid().ToString("N");
            var eval = new HarnessEvolutionResult(runId, HarnessEvolutionOutcome.ValidatedCandidate, baseVer, candVer, 2, 1, patchResult.Usage.Tokens ?? 1, 0m, "verified in isolated worker");
            var runDir = Path.Combine(root, "store", "runs", runId);
            Directory.CreateDirectory(runDir);
            await File.WriteAllTextAsync(Path.Combine(runDir, "journal.json"), JsonSerializer.Serialize(new { result = eval }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            var gate = new HarnessHostActivationGate(store, (_, _) => Task.FromResult(new HarnessActivationDecision(true, "live e2 verified")));
            var act = await gate.RequestActivationAsync("live-e2", candVer, eval);
            if (!act.Activated) throw new InvalidOperationException($"Activation gate failed: {act.Reason}");

            var pinned = await store.BindSessionAsync("live-e2-sess", "live-tags");
            var pluginCtx = new HarnessPluginContext("live-e2-sess", "live-tags", candVer.ContentHash, extRef.PackageHash);
            await using var isolated = await IsolatedHarnessPlugin.StartAsync(
                packagesDir, extRef, pluginCtx, new IsolatedPluginOptions { CallTimeout = TimeSpan.FromSeconds(15) });

            var tool = isolated.CreateProxyTools().Single(t => t.Descriptor.Id == "normalize_tags");
            var args = JsonDocument.Parse("""{"raw":" Beta , alpha, BETA ,  , Alpha "}""").RootElement.Clone();
            var toolRes = await tool.ExecuteAsync(new ToolInvocation("live-1", "normalize_tags", args), CancellationToken.None);
            var normalized = toolRes.Content.GetProperty("normalized").GetString();
            var workerPid = toolRes.Content.GetProperty("workerPid").GetInt32();
            var secretLeaked = toolRes.Content.TryGetProperty("secretProbe", out var sp) && sp.ValueKind != JsonValueKind.Null;

            if (normalized != "alpha,beta") throw new InvalidOperationException($"Unexpected isolated tool output: {normalized}");
            if (workerPid == Environment.ProcessId) throw new InvalidOperationException("Plugin did not run in a separate process!");
            if (secretLeaked) throw new InvalidOperationException("Host secret leaked into isolated plugin worker!");

            var interceptor = isolated.CreateProxyInterceptors().Single();
            var deny = await interceptor.InterceptAsync(new ToolInterceptionContext("live-e2-sess", "t1", "i1", "normalize_tags",
                JsonDocument.Parse("""{"raw":"FORBIDDEN"}""").RootElement.Clone(), ToolPermission.Unknown, root));
            if (deny.Decision != InterceptionDecision.Deny) throw new InvalidOperationException("Isolated interceptor failed to deny!");

            var ctxText = await isolated.CreateProxyUserContextProvider()!(new AgentRunRequest("live-e2-sess", "t1", [], "hi", 4), CancellationToken.None);
            var comp = await pinned.EvaluateCompletionWithIsolatedPluginAsync(
                isolated, new AgentRunRequest("live-e2-sess", "t1", [], "hi", 4), AgentRunOutcome.Completed, "alpha,beta");
            if (!comp.Accepted) throw new InvalidOperationException("Isolated completion check failed!");

            return new
            {
                passed = true,
                hostPid = Environment.ProcessId,
                workerPid,
                secretStripped = !secretLeaked,
                normalized,
                interceptorDenied = deny.Decision == InterceptionDecision.Deny,
                userContext = ctxText,
                completionAccepted = comp.Accepted,
                activatedRevision = act.Activation?.Revision,
                patchTokens = patchResult.Usage.Tokens,
                hypothesis = patchResult.Hypothesis
            };
        }
        finally
        {
            Environment.SetEnvironmentVariable("DOUGONG_LIVE_SECRET_PROBE", prevSecret);
        }
    }

    private static async Task<string> InitGitRepoAsync(string repo, string message)
    {
        foreach (var args in new[]
        {
            new[] { "init", "-q" },
            ["config", "user.email", "live@example.invalid"],
            ["config", "user.name", "LiveAcceptance"],
            ["add", "."],
            ["-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "commit", "-qm", message]
        })
        {
            var (code, text) = await RunProcAsync(repo, "git", args);
            if (code != 0) throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {text}");
        }
        var (rc, head) = await RunProcAsync(repo, "git", ["rev-parse", "HEAD"]);
        if (rc != 0) throw new InvalidOperationException("git rev-parse HEAD failed");
        return head.Trim();
    }

    private static async Task<(int Code, string Output)> RunProcAsync(string cwd, string exe, string[] args)
    {
        var psi = new ProcessStartInfo(exe) { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        return (p.ExitCode, await stdout + await stderr);
    }

    private sealed class RetryingLiveChatClient(IChatClient inner) : DelegatingChatClient(inner)
    {
        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var materialized = messages.ToList();
            for (var attempt = 1; ; attempt++)
            {
                var buffered = new List<ChatResponseUpdate>();
                Exception? wireError = null;
                try
                {
                    await foreach (var update in base.GetStreamingResponseAsync(materialized, options, cancellationToken))
                        buffered.Add(update);
                }
                catch (InvalidWireResponseException ex) when (attempt < 4 && !cancellationToken.IsCancellationRequested)
                {
                    wireError = ex;
                }

                if (wireError != null)
                {
                    Console.Error.WriteLine($"[live-retry] attempt {attempt} empty/thinking-only stream: {wireError.Message}");
                    await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
                    continue;
                }

                foreach (var update in buffered)
                    yield return update;
                yield break;
            }
        }
    }

    private sealed class LiveWire : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string? payload = null;
            if (request.Content != null)
            {
                var body = JsonNode.Parse(await request.Content.ReadAsStringAsync(ct))!;
                body["thinking"] = new JsonObject { ["type"] = "disabled" };
                if (body["tools"] is JsonArray { Count: 1 } tools && tools[0]?["name"]?.GetValue<string>() == "propose_edits")
                    body["tool_choice"] = new JsonObject { ["type"] = "tool", ["name"] = "propose_edits" };
                payload = body.ToJsonString();
            }

            Exception? lastEx = null;
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                using var clone = new HttpRequestMessage(request.Method, request.RequestUri);
                foreach (var h in request.Headers) clone.Headers.TryAddWithoutValidation(h.Key, h.Value);
                if (payload != null) clone.Content = new StringContent(payload, Encoding.UTF8, "application/json");
                try
                {
                    var resp = await base.SendAsync(clone, ct);
                    if (resp.IsSuccessStatusCode) return resp;
                    var errBody = await resp.Content.ReadAsStringAsync(ct);
                    var snippet = errBody.Length > 400 ? errBody[..400] : errBody;
                    Console.Error.WriteLine($"[live-wire] attempt {attempt} HTTP {(int)resp.StatusCode}: {snippet}");
                    if (attempt < 3 && (resp.StatusCode == HttpStatusCode.TooManyRequests || (int)resp.StatusCode >= 500))
                    {
                        resp.Dispose();
                        await Task.Delay(TimeSpan.FromSeconds(2 * attempt), ct);
                        continue;
                    }
                    // Rebuild content so downstream reader still sees the body.
                    resp.Content = new StringContent(errBody, Encoding.UTF8, resp.Content.Headers.ContentType?.MediaType ?? "application/json");
                    return resp;
                }
                catch (Exception ex) when (attempt < 3 && ex is HttpRequestException or IOException or TaskCanceledException && !ct.IsCancellationRequested)
                {
                    lastEx = ex;
                    Console.Error.WriteLine($"[live-wire] attempt {attempt} transient {ex.GetType().Name}: {ex.Message}");
                    await Task.Delay(TimeSpan.FromSeconds(2 * attempt), ct);
                }
            }
            throw lastEx ?? new HttpRequestException("LiveWire failed after retries.");
        }
    }
}
