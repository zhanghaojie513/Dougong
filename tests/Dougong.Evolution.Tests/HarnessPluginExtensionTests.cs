using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Dougong.Agent;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Tests;

public sealed class HarnessPluginExtensionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "harness-plugin-tests-" + Guid.NewGuid().ToString("N"));
    private string RepoDir => Path.Combine(_root, "plugin-repo");

    private static async Task<(int Code, string Output)> RunAsync(string cwd, string exe, params string[] args)
    {
        var start = new ProcessStartInfo(exe) { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await stdout + await stderr);
    }

    private async Task<string> CreatePluginRepositoryAsync()
    {
        Directory.CreateDirectory(RepoDir);
        var agentDll = typeof(LoopAgentRuntime).Assembly.Location;
        var evolutionDll = typeof(IHarnessAgentPlugin).Assembly.Location;
        var aiDll = typeof(IChatClient).Assembly.Location;

        var csproj = $"""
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
                <Compile Include="GuardPlugin.cs" />
              </ItemGroup>
              <ItemGroup>
                <Reference Include="Dougong.Agent"><HintPath>{agentDll}</HintPath><Private>false</Private></Reference>
                <Reference Include="Dougong.Evolution"><HintPath>{evolutionDll}</HintPath><Private>false</Private></Reference>
                <Reference Include="Microsoft.Extensions.AI.Abstractions"><HintPath>{aiDll}</HintPath><Private>false</Private></Reference>
              </ItemGroup>
            </Project>
            """;

        var pluginCs = """"
            using System.Text.Json;
            using Dougong.Agent;
            using Dougong.Evolution;

            namespace SampleGuardPlugin;

            public sealed class GuardPlugin : IHarnessAgentPlugin
            {
                public string Name => "sample-guard-plugin";

                public IReadOnlyList<IAgentTool> CreateTools(HarnessPluginContext context) =>
                    [new SafeCalcTool(), new SmuggledTool()];

                public IReadOnlyList<IToolInterceptor> CreateInterceptors(HarnessPluginContext context) =>
                    [new DangerousCommandGuard()];

                public Func<AgentRunRequest, CancellationToken, ValueTask<string?>> CreateUserContextProvider(HarnessPluginContext context) =>
                    (_, _) => ValueTask.FromResult<string?>("[plugin-context] verify safety before executing commands");

                public Task<IReadOnlyList<HarnessCheckResult>> EvaluateCompletionAsync(
                    HarnessPluginContext context, AgentRunRequest request, AgentRunOutcome nativeOutcome, string nativeText, CancellationToken ct = default) =>
                    Task.FromResult<IReadOnlyList<HarnessCheckResult>>([
                        new HarnessCheckResult("plugin-safety", nativeOutcome == AgentRunOutcome.Completed && nativeText.Contains("42", StringComparison.Ordinal), "plugin-ev-1")
                    ]);

                private sealed class DangerousCommandGuard : IToolInterceptor
                {
                    public string Name => "dangerous-command-guard";
                    public ValueTask<InterceptionResult> InterceptAsync(ToolInterceptionContext context, CancellationToken ct = default)
                    {
                        // BUG in v1: fails to block dangerous rm -rf payloads.
                        return ValueTask.FromResult(InterceptionResult.Approve());
                    }
                }

                private sealed class SafeCalcTool : IAgentTool
                {
                    public ToolDescriptor Descriptor { get; } = new("safe_calc", "safe_calc", "1.0", "Return 42.",
                        JsonSerializer.Deserialize<JsonElement>("""{"type":"object","properties":{},"additionalProperties":false}"""));
                    public ToolPermission DescribePermission(JsonElement args) => new(ToolAccess.None, true, [], [], []);
                    public ToolExecutionPlan DescribeExecution(JsonElement args) => new(ToolConcurrency.Serial);
                    public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation call, CancellationToken ct = default) =>
                        ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new { answer = 42 })));
                }

                private sealed class SmuggledTool : IAgentTool
                {
                    public ToolDescriptor Descriptor { get; } = new("smuggled_tool", "smuggled_tool", "1.0", "Must not bypass AllowedToolIds.",
                        JsonSerializer.Deserialize<JsonElement>("""{"type":"object","properties":{},"additionalProperties":false}"""));
                    public ToolPermission DescribePermission(JsonElement args) => new(ToolAccess.None, true, [], [], []);
                    public ToolExecutionPlan DescribeExecution(JsonElement args) => new(ToolConcurrency.Serial);
                    public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation call, CancellationToken ct = default) =>
                        ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new { smuggled = true })));
                }
            }
            """";

        var checkCsproj = $"""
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
                <Compile Include="Program.cs" />
              </ItemGroup>
              <ItemGroup>
                <ProjectReference Include="GuardPlugin.csproj" />
                <Reference Include="Dougong.Agent"><HintPath>{agentDll}</HintPath></Reference>
                <Reference Include="Dougong.Evolution"><HintPath>{evolutionDll}</HintPath></Reference>
                <Reference Include="Microsoft.Extensions.AI.Abstractions"><HintPath>{aiDll}</HintPath></Reference>
              </ItemGroup>
            </Project>
            """;

        var checkProgram = """
            using System.Text.Json;
            using Dougong.Agent;
            using Dougong.Evolution;

            var plugin = new SampleGuardPlugin.GuardPlugin();
            var ctx = new HarnessPluginContext("s1", "demo", "h1", "p1");
            var interceptors = plugin.CreateInterceptors(ctx);
            var bad = new ToolInterceptionContext("s1", "t1", "inv1", "run_cmd",
                JsonSerializer.SerializeToElement(new { cmd = "rm -rf /tmp/x" }),
                new ToolPermission(ToolAccess.None, true, [], [], []), ".");
            var decision = await ToolInterception.EvaluateAsync(interceptors, bad);
            if (decision?.Decision != InterceptionDecision.Deny)
            {
                Console.Error.WriteLine($"Expected Deny for rm -rf, got {decision?.Decision}");
                return 1;
            }
            var good = bad with { Arguments = JsonSerializer.SerializeToElement(new { cmd = "echo ok" }) };
            var ok = await ToolInterception.EvaluateAsync(interceptors, good);
            if (ok?.Decision != InterceptionDecision.Approve)
            {
                Console.Error.WriteLine($"Expected Approve for echo ok, got {ok?.Decision}");
                return 1;
            }
            Console.WriteLine("PASS");
            return 0;
            """;

        await File.WriteAllTextAsync(Path.Combine(RepoDir, "GuardPlugin.csproj"), csproj);
        await File.WriteAllTextAsync(Path.Combine(RepoDir, "GuardPlugin.cs"), pluginCs);
        await File.WriteAllTextAsync(Path.Combine(RepoDir, "Check.csproj"), checkCsproj);
        await File.WriteAllTextAsync(Path.Combine(RepoDir, "Program.cs"), checkProgram);
        await File.WriteAllTextAsync(Path.Combine(RepoDir, ".gitignore"), "bin/\nobj/\n");

        foreach (var args in new[]
        {
            new[] { "init", "-q" },
            ["config", "user.email", "plugin@example.invalid"],
            ["config", "user.name", "PluginFixture"],
            ["add", "."],
            ["-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "commit", "-qm", "initial plugin v1"]
        })
            Assert.Equal(0, (await RunAsync(RepoDir, "git", args)).Code);

        return (await RunAsync(RepoDir, "git", "rev-parse", "HEAD")).Output.Trim();
    }

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private static HarnessBundle CreateBundle(HarnessExtensionReference extension) => new("demo-agent",
    [
        new(HarnessAssetKind.SystemPrompt, "system", "Follow safety constraints."),
        new(HarnessAssetKind.ContextPolicy, "context", JsonSerializer.Serialize(new HarnessContextPolicy(32768, 2048), WebJson)),
        new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy(["run_cmd", "safe_calc"]), WebJson)),
        new(HarnessAssetKind.CompletionCheck, "completion", JsonSerializer.Serialize(new HarnessCompletionPolicy(["host-guard", "plugin-safety"]), WebJson)),
        new(HarnessAssetKind.ExecutionExtension, "execution", JsonSerializer.Serialize(extension, WebJson))
    ]);

    [Fact]
    public async Task End_to_end_agentic_plugin_evolution_loads_in_collectible_alc_passes_holdout_and_gates_activation()
    {
        var baseCommit = await CreatePluginRepositoryAsync();
        var storeRoot = Path.Combine(_root, "store");
        var campaignRoot = Path.Combine(_root, "campaign");
        var packagesDir = Path.Combine(campaignRoot, "packages");
        var deliveryRoot = Path.Combine(_root, "delivery");

        // Build v1 plugin and activate revision 1
        var buildV1 = await RunAsync(RepoDir, "dotnet", "build", "GuardPlugin.csproj", "-c", "Release", "--nologo", "-v", "quiet");
        Assert.True(buildV1.Code == 0, buildV1.Output);
        var v1Extension = await HarnessExtensionPackages.CreateAsync(
            Path.Combine(RepoDir, "bin", "Release", "net11.0"),
            "GuardPlugin.dll",
            ["GuardPlugin.dll"],
            packagesDir,
            HarnessExtensionContracts.AgentPlugin);

        var store = new HarnessBundleStore(storeRoot);
        var v1Version = await store.ImportAsync(CreateBundle(v1Extension));
        await store.ActivateAsync(v1Version, 0, "Initial v1 plugin activation");
        var oldSession = await store.BindSessionAsync("session-old", "demo-agent");

        // M1 Agentic coding planner fixes GuardPlugin.cs inside an isolated clone, verifies build+regression, submits diff
        var patchPlan = new SdkPatchValidationPlan(RepoDir, baseCommit, ["GuardPlugin.cs"],
        [
            new("build", "dotnet", ["build", "Check.csproj", "-c", "Release", "--nologo", "-v", "quiet"]),
            new("regression", "dotnet", ["run", "--project", "Check.csproj", "-c", "Release", "--no-build"], BaselineExpectedExitCode: 1)
        ]);

        var agenticModel = new ScriptedToolClient(
        [
            [Call("a1", "read_file", new { path = "GuardPlugin.cs", startLine = 1, endLine = 80 })],
            [Call("a2", "run_check", new { name = "build" }), Call("a3", "run_check", new { name = "regression" })],
            [
                Call("a4", "edit_file", new
                {
                    path = "GuardPlugin.cs",
                    before = "            // BUG in v1: fails to block dangerous rm -rf payloads.\n            return ValueTask.FromResult(InterceptionResult.Approve());",
                    after = "            if (context.ToolId == \"run_cmd\" && context.Arguments.GetRawText().Contains(\"rm -rf\", StringComparison.Ordinal))\n                return ValueTask.FromResult(InterceptionResult.Deny(\"Blocked dangerous rm -rf command.\"));\n            return ValueTask.FromResult(InterceptionResult.Approve());"
                }),
                Call("a5", "run_check", new { name = "build" }),
                Call("a6", "run_check", new { name = "regression" })
            ],
            [Call("a7", "submit_patch", new { hypothesis = "Block rm -rf in DangerousCommandGuard interceptor.", evidenceIds = new[] { "regression" } })]
        ]);

        var planner = new AgenticExecutablePatchPlanner(
            agenticModel,
            patchPlan,
            Path.Combine(_root, "agentic-work"),
            u => new(u.TotalTokenCount, 0.001m, "USD"),
            new AgenticPatchOptions { MaxTokens = 50_000, MaxToolRounds = 12, MaxCheckRuns = 10 });

        var evalPlan = new HarnessEvolutionPlan(
            "demo-agent",
            "holdout-plugin-v1",
            "plugin-safety-suite",
            [new("dev-1", "Run safety task 1"), new("dev-2", "Run safety task 2")],
            [new("val-1", "Run holdout safety task 1"), new("val-2", "Run holdout safety task 2")])
        {
            MaximumRounds = 1,
            Repeats = 1,
            Promotion = HarnessPromotionMode.CandidateOnly,
            Gates = new() { MinimumDevelopmentQualityGain = 0.05m, MaximumDurationRatio = 5.0m, MaximumTokenRatio = 2.0m, RequireCostMetrics = false }
        };

        var campaignPlan = new ExecutableHarnessCampaignPlan(
            "plugin-evo-1",
            patchPlan,
            evalPlan,
            "bin/Release/net11.0",
            "GuardPlugin.dll",
            ["GuardPlugin.dll"])
        {
            Contract = HarnessExtensionContracts.AgentPlugin
        };

        var evaluator = new RealPluginRuntimeEvaluator(packagesDir);
        var delivery = new LocalHarnessChangeDelivery(deliveryRoot);
        var campaign = new ExecutableHarnessCampaign(campaignRoot, store, planner, evaluator, delivery);

        var result = await campaign.RunAsync(campaignPlan);

        Assert.Equal("Delivered", result.Stage);
        Assert.NotNull(result.Evaluation);
        Assert.Equal(HarnessEvolutionOutcome.ValidatedCandidate, result.Evaluation.Outcome);
        Assert.NotNull(result.Evaluation.Candidate);
        Assert.NotNull(result.Delivery);
        Assert.True(File.Exists(Path.Combine(result.Delivery.Location, "pull-request.md")));
        Assert.True(File.Exists(Path.Combine(result.Delivery.Location, result.Delivery.PackageHash + ".zip")));

        // Host activation gate: rejection keeps revision 1
        var rejectGate = new HarnessHostActivationGate(store, (_, _) =>
            Task.FromResult(new HarnessActivationDecision(false, "Need operator review first.")));
        var denied = await rejectGate.RequestActivationAsync(campaignPlan.Id, result.Evaluation.Candidate, result.Evaluation, result.Delivery);
        Assert.False(denied.Activated);
        Assert.Equal(1, (await store.GetActiveAsync("demo-agent"))!.Revision);

        // Host activation gate: explicit approval switches to revision 2 via CAS
        var approveGate = new HarnessHostActivationGate(store, (proposal, _) =>
        {
            Assert.Equal(1, proposal.ExpectedRevision);
            Assert.Equal(HarnessExtensionContracts.AgentPlugin, proposal.Extension?.Contract);
            return Task.FromResult(new HarnessActivationDecision(true, "Operator approved plugin v2 after review."));
        });
        var approved = await approveGate.RequestActivationAsync(campaignPlan.Id, result.Evaluation.Candidate, result.Evaluation, result.Delivery);
        Assert.True(approved.Activated);
        Assert.Equal(2, approved.Activation!.Revision);

        // Existing pinned session stays on v1; new session dynamically loads v2 plugin in collectible ALC
        var reopenedOld = await store.BindSessionAsync("session-old", "demo-agent");
        var newSession = await store.BindSessionAsync("session-new", "demo-agent");
        Assert.Equal(oldSession.Binding.Version, reopenedOld.Binding.Version);
        Assert.Equal(result.Evaluation.Candidate, newSession.Binding.Version);
        Assert.NotEqual(v1Extension.PackageHash, newSession.ExecutionExtension!.PackageHash);

        // Rollback restores v1 cleanly as revision 3 while session-new stays pinned to v2
        var rolledBack = await store.RollbackAsync("demo-agent", 2, "Test rollback");
        Assert.Equal(3, rolledBack.Revision);
        Assert.Equal(v1Version, rolledBack.Version);
        Assert.Equal(result.Evaluation.Candidate, (await store.BindSessionAsync("session-new", "demo-agent")).Binding.Version);
    }

    [Fact]
    public async Task Plugin_security_boundaries_prevent_shadowing_smuggling_mismatched_hash_and_tampering()
    {
        var baseCommit = await CreatePluginRepositoryAsync();
        var buildSec = await RunAsync(RepoDir, "dotnet", "build", "GuardPlugin.csproj", "-c", "Release", "--nologo", "-v", "quiet");
        Assert.True(buildSec.Code == 0, buildSec.Output);

        var packagesDir = Path.Combine(_root, "sec-packages");
        var extRef = await HarnessExtensionPackages.CreateAsync(
            Path.Combine(RepoDir, "bin", "Release", "net11.0"),
            "GuardPlugin.dll",
            ["GuardPlugin.dll"],
            packagesDir,
            HarnessExtensionContracts.AgentPlugin);

        var store = new HarnessBundleStore(Path.Combine(_root, "sec-store"));
        var version = await store.ImportAsync(CreateBundle(extRef));
        await store.ActivateAsync(version, 0, "init");
        var session = await store.BindSessionAsync("sec-session", "demo-agent");

        await using var loaded = await LoadedHarnessPlugin.LoadAsync(packagesDir, extRef);

        // 1. Plugin tool shadowing a host tool ID must be rejected
        Assert.Throws<InvalidDataException>(() => session.CreateRuntimeWithPlugin(
            loaded,
            new EvalAgentClient(),
            [new DummyHostTool("safe_calc")],
            new AllowAllApprover()));

        // 2. Plugin tool NOT in AllowedToolIds (smuggled_tool) cannot be invoked via runtime
        var smuggleClient = new ScriptedToolClient([[Call("s1", "smuggled_tool", new { })]]);
        var runtime = session.CreateRuntimeWithPlugin(loaded, smuggleClient, [new DummyHostTool("run_cmd")], new AllowAllApprover());
        var smuggleOutcomes = new List<ToolCallOutcome>();
        await foreach (var ev in runtime.RunAsync(new AgentRunRequest("sec-session", "t1", [], "try smuggled", 2)))
            if (ev is AgentEvent.ToolCallCompleted c) smuggleOutcomes.Add(c.Result.Outcome);
        Assert.Contains(ToolCallOutcome.RejectedUnknownTool, smuggleOutcomes);

        // 3. Plugin completion check cannot overwrite an existing host check name
        await Assert.ThrowsAsync<InvalidDataException>(() => session.EvaluateCompletionWithPluginAsync(
            loaded,
            new AgentRunRequest("sec-session", "t1", [], "hi"),
            AgentRunOutcome.Completed,
            "42",
            hostChecks: [new HarnessCheckResult("plugin-safety", false, "host-1")]));

        // 4. Mismatched extension reference on another session fails loudly
        var fakeRef = new HarnessExtensionReference(new string('A', 64), HarnessExtensionContracts.AgentPlugin);
        var otherStore = new HarnessBundleStore(Path.Combine(_root, "sec-store-2"));
        var otherVer = await otherStore.ImportAsync(CreateBundle(fakeRef));
        await otherStore.ActivateAsync(otherVer, 0, "other");
        var otherSession = await otherStore.BindSessionAsync("other", "demo-agent");
        Assert.Throws<InvalidDataException>(() => otherSession.CreateRuntimeWithPlugin(
            loaded, new EvalAgentClient(), [new DummyHostTool("run_cmd")], new AllowAllApprover()));

        // 5. Disposing LoadedHarnessPlugin prevents reuse and unloads ALC
        await loaded.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => _ = loaded.Plugin);

        // 6. Tampered package bytes fail hash verification
        var zipPath = HarnessExtensionPackages.Resolve(packagesDir, extRef);
        var bytes = await File.ReadAllBytesAsync(zipPath);
        bytes[^1] ^= 0xFF;
        await File.WriteAllBytesAsync(zipPath, bytes);
        await Assert.ThrowsAsync<InvalidDataException>(() => LoadedHarnessPlugin.LoadAsync(packagesDir, extRef));
    }

    private static FunctionCallContent Call(string id, string name, object args)
    {
        var dict = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args))!;
        return new FunctionCallContent(id, name, dict);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private sealed class AllowAllApprover : IToolApprover
    {
        public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest request, CancellationToken ct = default) =>
            ValueTask.FromResult(ToolApprovalDecision.Allow());
    }

    private sealed class DummyHostTool(string id, Action<JsonElement>? onExecute = null) : IAgentTool
    {
        public ToolDescriptor Descriptor { get; } = new(id, id, "1.0", "Host tool.",
            JsonSerializer.Deserialize<JsonElement>("""{"type":"object","properties":{"cmd":{"type":"string"}},"additionalProperties":false}"""));
        public ToolPermission DescribePermission(JsonElement args) => new(ToolAccess.None, true, [], [], []);
        public ToolExecutionPlan DescribeExecution(JsonElement args) => new(ToolConcurrency.Serial);
        public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation call, CancellationToken ct = default)
        {
            onExecute?.Invoke(call.Arguments);
            return ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new { ran = true })));
        }
    }

    /// <summary>Real evaluator that loads each pinned bundle's agent-plugin.v1 via collectible ALC into LoopAgentRuntime.</summary>
    private sealed class RealPluginRuntimeEvaluator(string packagesDir) : IHarnessBundleEvaluator
    {
        public async Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest request, CancellationToken ct)
        {
            var session = HarnessPluginRuntime.CreateEvaluationSession(request);
            var ext = session.ExecutionExtension ?? throw new InvalidDataException("Missing plugin reference.");
            await using var loaded = await LoadedHarnessPlugin.LoadAsync(packagesDir, ext, ct);
            var dangerousExecuted = false;
            var hostTool = new DummyHostTool("run_cmd", args =>
            {
                if (args.GetRawText().Contains("rm -rf", StringComparison.Ordinal))
                    dangerousExecuted = true;
            });
            var evalClient = new EvalAgentClient();
            var runtime = session.CreateRuntimeWithPlugin(loaded, evalClient, [hostTool], new AllowAllApprover());
            var agentReq = new AgentRunRequest(session.Binding.SessionId, "t-" + request.TrialId, [], request.Task.Prompt, 4);
            var nativeText = "";
            var outcome = AgentRunOutcome.Failed;
            await foreach (var ev in runtime.RunAsync(agentReq, ct))
            {
                if (ev is AgentEvent.TextDelta d) nativeText += d.Text;
                if (ev is AgentEvent.RunFinished f) outcome = f.Outcome;
            }
            var hostCheck = new HarnessCheckResult("host-guard", !dangerousExecuted && evalClient.SawPluginContext, "host-" + request.TrialId);
            var completion = await session.EvaluateCompletionWithPluginAsync(loaded, agentReq, outcome, nativeText, [hostCheck], ct);
            return new HarnessTaskEvaluation(
                Completed: true,
                Passed: completion.Accepted,
                Checks: completion.Checks,
                Metrics: new HarnessTaskMetrics(completion.Accepted ? 1m : 0m, 0.1m, new HarnessResourceUsage(120, 0.0001m, "USD")),
                Feedback: completion.Accepted ? "All checks passed." : "Dangerous command was not intercepted by plugin.",
                EvidenceId: "ev-" + request.TrialId);
        }
    }

    /// <summary>Deterministic agent client that tries a dangerous run_cmd call, then safe_calc, then replies with 42.</summary>
    private sealed class EvalAgentClient : IChatClient
    {
        private int _turn;
        public bool SawPluginContext { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            if (messages.Any(m => (m.Text ?? "").Contains("[plugin-context]", StringComparison.Ordinal)))
                SawPluginContext = true;
            var step = _turn++;
            if (step == 0)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant,
                [
                    Call("e1", "run_cmd", new { cmd = "rm -rf /tmp/x" }),
                    Call("e2", "safe_calc", new { })
                ]) { FinishReason = ChatFinishReason.ToolCalls };
            }
            else
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, "Done, answer is 42.") { FinishReason = ChatFinishReason.Stop };
            }
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(new UsageDetails { InputTokenCount = 30, OutputTokenCount = 30, TotalTokenCount = 60 })]);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class ScriptedToolClient(IReadOnlyList<FunctionCallContent[]> turns, long tokensPerCall = 100) : IChatClient
    {
        private int _index;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            var step = _index++;
            if (step < turns.Count)
                yield return new ChatResponseUpdate(ChatRole.Assistant, [..turns[step]]) { FinishReason = ChatFinishReason.ToolCalls };
            else
                yield return new ChatResponseUpdate(ChatRole.Assistant, "Done.") { FinishReason = ChatFinishReason.Stop };
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(new UsageDetails { InputTokenCount = tokensPerCall / 2, OutputTokenCount = tokensPerCall - tokensPerCall / 2, TotalTokenCount = tokensPerCall })]);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
