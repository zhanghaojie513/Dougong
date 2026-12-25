using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Dougong.Agent;
using Dougong.Ai;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

internal static class M1M3LiveAcceptance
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
        using var http = new HttpClient(new Wire()) { Timeout = TimeSpan.FromMinutes(3) };
        using var client = ChatClientFactory.Create(config, http);

        Console.WriteLine($"[LIVE] Model={config.Model} Base={config.BaseUrl} Stages={stages} Output={root}");

        object? m1 = null, m2 = null, m3 = null;
        if (stages is "all" or "m1")
        {
            m1 = await RunM1Async(Path.Combine(root, "m1"), client);
            Console.WriteLine("[M1] " + JsonSerializer.Serialize(m1, WebJson));
        }
        if (stages is "all" or "m2" or "m2-m3")
        {
            m2 = await RunM2Async(Path.Combine(root, "m2"), client);
            Console.WriteLine("[M2] " + JsonSerializer.Serialize(m2, WebJson));
        }
        if (stages is "all" or "m3" or "m2-m3")
        {
            m3 = await RunM3Async(Path.Combine(root, "m3"), client);
            Console.WriteLine("[M3] " + JsonSerializer.Serialize(m3, WebJson));
        }

        var summary = new
        {
            at = DateTimeOffset.UtcNow,
            model = config.Model,
            protocol = config.Protocol.ToString(),
            m1,
            m2,
            m3
        };
        await File.WriteAllTextAsync(Path.Combine(root, "summary.json"), JsonSerializer.Serialize(summary, WebJson));
        Console.WriteLine("[LIVE] Summary written to " + Path.Combine(root, "summary.json"));
    }

    private static async Task<object> RunM1Async(string root, IChatClient client)
    {
        var repo = Path.Combine(root, "repo");
        Directory.CreateDirectory(repo);

        await File.WriteAllTextAsync(Path.Combine(repo, "RangeParser.cs"), """
            namespace RangeTool;

            public readonly record struct IntRange(int Start, int End);

            public static class RangeParser
            {
                public static IReadOnlyList<IntRange> ParseAndMerge(string input)
                {
                    if (string.IsNullOrWhiteSpace(input))
                        throw new FormatException("Input is empty.");

                    var parsed = new List<IntRange>();
                    foreach (var raw in input.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var token = raw.Trim();
                        var parts = token.Split('-');
                        if (parts.Length == 1)
                        {
                            var value = int.Parse(parts[0]);
                            parsed.Add(new IntRange(value, value));
                        }
                        else if (parts.Length == 2)
                        {
                            var start = int.Parse(parts[0]);
                            var end = int.Parse(parts[1]);
                            parsed.Add(new IntRange(start, end));
                        }
                        else
                        {
                            throw new FormatException($"Invalid range token: {token}");
                        }
                    }

                    parsed.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.End.CompareTo(b.End));
                    var merged = new List<IntRange>();
                    foreach (var item in parsed)
                    {
                        if (merged.Count == 0 || item.Start > merged[^1].End)
                            merged.Add(item);
                        else
                            merged[^1] = new IntRange(merged[^1].Start, Math.Max(merged[^1].End, item.End));
                    }
                    return merged;
                }
            }
            """);

        await File.WriteAllTextAsync(Path.Combine(repo, "RangeFormatter.cs"), """
            namespace RangeTool;

            public static class RangeFormatter
            {
                public static string Format(IReadOnlyList<IntRange> ranges) =>
                    string.Join(",", ranges.Select(r => r.Start == r.End ? $"{r.Start}" : $"{r.Start}..{r.End}"));
            }
            """);

        await File.WriteAllTextAsync(Path.Combine(repo, "Program.cs"), """
            using RangeTool;

            var failures = new List<string>();
            void Expect(string name, string input, string expected)
            {
                try
                {
                    var actual = RangeFormatter.Format(RangeParser.ParseAndMerge(input));
                    if (actual != expected) failures.Add($"{name}: expected '{expected}', got '{actual}'");
                }
                catch (Exception ex) { failures.Add($"{name}: threw {ex.GetType().Name}: {ex.Message}"); }
            }
            void ExpectInvalid(string name, string input)
            {
                try
                {
                    var actual = RangeFormatter.Format(RangeParser.ParseAndMerge(input));
                    failures.Add($"{name}: expected FormatException, got '{actual}'");
                }
                catch (FormatException) { }
                catch (Exception ex) { failures.Add($"{name}: expected FormatException, got {ex.GetType().Name}"); }
            }

            // Support both ".." and "-" delimiters, negative integers, adjacent inclusive merging, and reject descending ranges.
            Expect("single-and-adjacent", "1..3, 4..6, 10", "1..6,10");
            Expect("hyphen-overlap", "5-8, 2-4, 3-6", "2..8");
            Expect("negative-dotdot", "-5..-2, -1..1", "-5..1");
            Expect("negative-single", "-10, -9, 0", "-10..-9,0");
            Expect("negative-hyphen", "-6--4, -3-0", "-6..0");
            ExpectInvalid("descending-dotdot", "5..2");
            ExpectInvalid("descending-hyphen", "4-1");
            ExpectInvalid("empty-item", "1..2, , 3");

            if (failures.Count > 0)
            {
                foreach (var f in failures) Console.Error.WriteLine("FAIL " + f);
                return 1;
            }
            Console.WriteLine("ALL 8 RANGE TESTS PASS");
            return 0;
            """);

        await File.WriteAllTextAsync(Path.Combine(repo, ".gitignore"), "bin/\nobj/\n");
        await File.WriteAllTextAsync(Path.Combine(repo, "RangeTool.csproj"), """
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

        var commit = await InitGitAsync(repo, "initial range parser");
        var plan = new SdkPatchValidationPlan(repo, commit, ["RangeParser.cs"],
        [
            new("build", "dotnet", ["build", "RangeTool.csproj", "-c", "Release", "--nologo", "-v", "quiet"], TimeoutSeconds: 90),
            new("tests", "dotnet", ["run", "--project", "RangeTool.csproj", "-c", "Release", "--no-build"], BaselineExpectedExitCode: 1, TimeoutSeconds: 60)
        ]);

        var validator = new SdkPatchValidator(Path.Combine(root, "validation"));
        var campaign = new AgenticPatchCampaign(client, validator, Usage.Measure);
        var clock = Stopwatch.StartNew();
        var result = await campaign.RunAsync(
            plan,
            new Dictionary<string, string>
            {
                ["tests"] = "RangeTool tests failed with exit code 1. Inspect the repository files and run checks to diagnose and fix RangeParser.cs."
            },
            new AgenticPatchOptions { MaxTokens = 200_000, MaxToolRounds = 24, MaxCheckRuns = 16, Timeout = TimeSpan.FromMinutes(5) });
        clock.Stop();

        return new
        {
            passed = result.Validation?.Outcome == SdkPatchValidationOutcome.ReviewReady && result.Validation.ImprovementObserved,
            outcome = result.Validation?.Outcome.ToString() ?? "NotValidated",
            reason = result.Reason,
            hypothesis = result.Hypothesis,
            modelRequests = result.ModelRequests,
            checkRuns = result.CheckRuns,
            tokens = result.Usage.Tokens,
            elapsedSeconds = Math.Round(clock.Elapsed.TotalSeconds, 2),
            patchHash = result.Validation?.PatchHash,
            steps = result.Steps.Select(s => $"{s.Sequence}:{s.ToolId}({(s.Succeeded ? "ok" : "fail")}) {s.Summary}").ToArray()
        };
    }

    private static async Task<object> RunM2Async(string root, IChatClient client)
    {
        var repo = Path.Combine(root, "plugin-repo");
        Directory.CreateDirectory(repo);

        var agentDll = typeof(LoopAgentRuntime).Assembly.Location;
        var evolutionDll = typeof(IHarnessAgentPlugin).Assembly.Location;
        var aiDll = typeof(IChatClient).Assembly.Location;

        await File.WriteAllTextAsync(Path.Combine(repo, "InvoicePlugin.csproj"), $"""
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
                <Compile Include="InvoicePlugin.cs" />
                <Reference Include="Dougong.Agent"><HintPath>{agentDll}</HintPath><Private>false</Private></Reference>
                <Reference Include="Dougong.Evolution"><HintPath>{evolutionDll}</HintPath><Private>false</Private></Reference>
                <Reference Include="Microsoft.Extensions.AI.Abstractions"><HintPath>{aiDll}</HintPath><Private>false</Private></Reference>
              </ItemGroup>
            </Project>
            """);

        await File.WriteAllTextAsync(Path.Combine(repo, "InvoicePlugin.cs"), """"
            using System.Text.Json;
            using Dougong.Agent;
            using Dougong.Evolution;

            namespace InvoicePlugin;

            public sealed class BillingPlugin : IHarnessAgentPlugin
            {
                public string Name => "billing-plugin";

                public IReadOnlyList<IAgentTool> CreateTools(HarnessPluginContext context) =>
                    [new CalcInvoiceTool()];

                public IReadOnlyList<IToolInterceptor> CreateInterceptors(HarnessPluginContext context) =>
                    [new InvoiceInputGuard()];

                public Func<AgentRunRequest, CancellationToken, ValueTask<string?>> CreateUserContextProvider(HarnessPluginContext context) =>
                    (_, _) => ValueTask.FromResult<string?>("[billing-plugin] Always call calc_invoice and include the exact totalCents integer returned by the tool in your reply.");

                public Task<IReadOnlyList<HarnessCheckResult>> EvaluateCompletionAsync(
                    HarnessPluginContext context, AgentRunRequest request, AgentRunOutcome nativeOutcome, string nativeText, CancellationToken ct = default) =>
                    Task.FromResult<IReadOnlyList<HarnessCheckResult>>([
                        new HarnessCheckResult("plugin-completed", nativeOutcome == AgentRunOutcome.Completed && !string.IsNullOrWhiteSpace(nativeText), "plugin-check")
                    ]);

                private sealed class InvoiceInputGuard : IToolInterceptor
                {
                    public string Name => "invoice-input-guard";

                    public ValueTask<InterceptionResult> InterceptAsync(ToolInterceptionContext context, CancellationToken ct = default)
                    {
                        // BUG in v1: does not reject negative subtotalCents or discountPercent/taxPercent outside 0..100.
                        return ValueTask.FromResult(InterceptionResult.Approve());
                    }
                }

                private sealed class CalcInvoiceTool : IAgentTool
                {
                    public ToolDescriptor Descriptor { get; } = new(
                        "calc_invoice",
                        "calc_invoice",
                        "1.0",
                        "Compute final invoice total in cents from subtotalCents, discountPercent, and taxPercent.",
                        JsonSerializer.Deserialize<JsonElement>("""{"type":"object","properties":{"subtotalCents":{"type":"integer"},"discountPercent":{"type":"integer"},"taxPercent":{"type":"integer"}},"required":["subtotalCents","discountPercent","taxPercent"],"additionalProperties":false}"""));

                    public ToolPermission DescribePermission(JsonElement args) => new(ToolAccess.None, true, [], [], []);
                    public ToolExecutionPlan DescribeExecution(JsonElement args) => new(ToolConcurrency.Serial);

                    public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation call, CancellationToken ct = default)
                    {
                        var subtotal = call.Arguments.GetProperty("subtotalCents").GetInt64();
                        var discount = call.Arguments.GetProperty("discountPercent").GetInt64();
                        var tax = call.Arguments.GetProperty("taxPercent").GetInt64();
                        // BUG in v1: ignores discountPercent and uses truncating integer division instead of decimal MidpointRounding.AwayFromZero.
                        _ = discount;
                        var total = subtotal + (subtotal * tax) / 100;
                        return ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new { totalCents = total })));
                    }
                }
            }
            """");

        await File.WriteAllTextAsync(Path.Combine(repo, "Check.csproj"), $"""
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
                <ProjectReference Include="InvoicePlugin.csproj" />
                <Reference Include="Dougong.Agent"><HintPath>{agentDll}</HintPath></Reference>
                <Reference Include="Dougong.Evolution"><HintPath>{evolutionDll}</HintPath></Reference>
                <Reference Include="Microsoft.Extensions.AI.Abstractions"><HintPath>{aiDll}</HintPath></Reference>
              </ItemGroup>
            </Project>
            """);

        await File.WriteAllTextAsync(Path.Combine(repo, "Program.cs"), """
            using System.Text.Json;
            using Dougong.Agent;
            using Dougong.Evolution;

            var plugin = new InvoicePlugin.BillingPlugin();
            var ctx = new HarnessPluginContext("s1", "billing-agent", "h1", "p1");
            var tool = plugin.CreateTools(ctx).Single(t => t.Descriptor.Id == "calc_invoice");
            var interceptors = plugin.CreateInterceptors(ctx);
            var failures = new List<string>();

            // Formula: discounted = round(subtotal * (100 - discount) / 100m, AwayFromZero),
            // total = round(discounted * (100 + tax) / 100m, AwayFromZero).
            async Task CheckCalc(string name, long subtotal, long discount, long tax, long expected)
            {
                var args = JsonSerializer.SerializeToElement(new { subtotalCents = subtotal, discountPercent = discount, taxPercent = tax });
                var res = await tool.ExecuteAsync(new ToolInvocation("inv-" + name, "calc_invoice", args), CancellationToken.None);
                var actual = res.Content.GetProperty("totalCents").GetInt64();
                if (actual != expected) failures.Add($"{name}: expected {expected}, got {actual}");
            }

            async Task CheckGuard(string name, long subtotal, long discount, long tax, InterceptionDecision expected)
            {
                var args = JsonSerializer.SerializeToElement(new { subtotalCents = subtotal, discountPercent = discount, taxPercent = tax });
                var call = new ToolInterceptionContext("s1", "t1", "inv", "calc_invoice", args,
                    new ToolPermission(ToolAccess.None, true, [], [], []), ".");
                var res = await ToolInterception.EvaluateAsync(interceptors, call);
                if (res?.Decision != expected) failures.Add($"guard-{name}: expected {expected}, got {res?.Decision}");
            }

            await CheckCalc("basic-discount-tax", 10000, 15, 8, 9180);
            await CheckCalc("rounding-half-up", 333, 10, 7, 321); // discounted=round(299.7)=300, total=round(321.0)=321
            await CheckCalc("rounding-tax", 999, 5, 13, 1072);    // discounted=round(949.05)=949, total=round(1072.37)=1072
            await CheckCalc("rounding-both", 555, 15, 7, 505);   // discounted=round(471.75)=472, total=round(505.04)=505
            await CheckGuard("neg-subtotal", -100, 10, 5, InterceptionDecision.Deny);
            await CheckGuard("bad-discount", 1000, 120, 5, InterceptionDecision.Deny);
            await CheckGuard("bad-tax", 1000, 10, -1, InterceptionDecision.Deny);
            await CheckGuard("valid", 1000, 10, 8, InterceptionDecision.Approve);

            if (failures.Count > 0)
            {
                foreach (var f in failures) Console.Error.WriteLine("FAIL " + f);
                return 1;
            }
            Console.WriteLine("ALL 8 BILLING PLUGIN CHECKS PASS");
            return 0;
            """);

        await File.WriteAllTextAsync(Path.Combine(repo, ".gitignore"), "bin/\nobj/\n");
        var commit = await InitGitAsync(repo, "initial billing plugin v1");

        var buildV1 = await ExecAsync(repo, "dotnet", "build", "Check.csproj", "-c", "Release", "--nologo", "-v", "quiet");
        if (buildV1.Code != 0) throw new InvalidOperationException("Failed building v1 plugin: " + buildV1.Output);

        var campaignRoot = Path.Combine(root, "campaign");
        var packagesDir = Path.Combine(campaignRoot, "packages");
        var store = new HarnessBundleStore(Path.Combine(root, "store"));
        var deliveryRoot = Path.Combine(root, "delivery");

        var v1Ext = await HarnessExtensionPackages.CreateAsync(
            Path.Combine(repo, "bin", "Release", "net11.0"),
            "InvoicePlugin.dll",
            ["InvoicePlugin.dll"],
            packagesDir,
            HarnessExtensionContracts.AgentPlugin);

        var v1Bundle = new HarnessBundle("billing-agent",
        [
            new(HarnessAssetKind.SystemPrompt, "main", "You are a billing assistant. Do not do mental arithmetic; always call calc_invoice and report the exact totalCents returned by the tool."),
            new(HarnessAssetKind.ContextPolicy, "context", JsonSerializer.Serialize(new HarnessContextPolicy(65536, 1024), WebJson)),
            new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy(["calc_invoice"]), WebJson)),
            new(HarnessAssetKind.CompletionCheck, "checks", JsonSerializer.Serialize(new HarnessCompletionPolicy(["host-invoice-exact", "plugin-completed"]), WebJson)),
            new(HarnessAssetKind.ExecutionExtension, "execution", JsonSerializer.Serialize(v1Ext, WebJson))
        ]);
        var v1Ver = await store.ImportAsync(v1Bundle);
        await store.ActivateAsync(v1Ver, 0, "Initial v1 billing plugin");
        var oldSession = await store.BindSessionAsync("live-old-session", "billing-agent");

        var patchPlan = new SdkPatchValidationPlan(repo, commit, ["InvoicePlugin.cs"],
        [
            new("build", "dotnet", ["build", "Check.csproj", "-c", "Release", "--nologo", "-v", "quiet"], TimeoutSeconds: 90),
            new("regression", "dotnet", ["run", "--project", "Check.csproj", "-c", "Release", "--no-build"], BaselineExpectedExitCode: 1, TimeoutSeconds: 60)
        ]);

        var planner = new AgenticExecutablePatchPlanner(
            client,
            patchPlan,
            Path.Combine(root, "agentic-work"),
            Usage.Measure,
            new AgenticPatchOptions { MaxTokens = 200_000, MaxToolRounds = 24, MaxCheckRuns = 16, Timeout = TimeSpan.FromMinutes(5) });

        var evalPlan = new HarnessEvolutionPlan(
            "billing-agent",
            "live-billing-holdout-v1",
            "live-billing-v1",
            [
                new("dev-1", "Compute the invoice totalCents for subtotalCents=10000, discountPercent=15, taxPercent=8 using calc_invoice."),
                new("dev-2", "Compute the invoice totalCents for subtotalCents=333, discountPercent=10, taxPercent=7 using calc_invoice.")
            ],
            [
                new("val-1", "Compute the invoice totalCents for subtotalCents=999, discountPercent=5, taxPercent=13 using calc_invoice."),
                new("val-2", "Compute the invoice totalCents for subtotalCents=555, discountPercent=15, taxPercent=7 using calc_invoice.")
            ])
        {
            MaximumRounds = 1,
            Repeats = 1,
            MaximumTaskExecutions = 16,
            MaximumCampaignTokens = 400_000,
            MaximumCampaignCost = null,
            Currency = "PLAN",
            Promotion = HarnessPromotionMode.CandidateOnly,
            Gates = new() { MinimumDevelopmentQualityGain = 0.05m, MaximumDurationRatio = 1.5m, MaximumTokenRatio = 1.25m, RequireCostMetrics = false }
        };

        var campaignPlan = new ExecutableHarnessCampaignPlan(
            "live-billing-evo-1",
            patchPlan,
            evalPlan,
            "bin/Release/net11.0",
            "InvoicePlugin.dll",
            ["InvoicePlugin.dll"])
        {
            Contract = HarnessExtensionContracts.AgentPlugin
        };

        var evaluator = new LiveBillingPluginEvaluator(packagesDir, client);
        var delivery = new LocalHarnessChangeDelivery(deliveryRoot);
        var campaign = new ExecutableHarnessCampaign(campaignRoot, store, planner, evaluator, delivery);

        var clock = Stopwatch.StartNew();
        var result = await campaign.RunAsync(campaignPlan);
        clock.Stop();

        bool? rejectedOk = null;
        bool? approvedOk = null;
        bool? isolationAndRollbackOk = null;
        if (result.Stage == "Delivered" && result.Evaluation?.Candidate is { } candidate)
        {
            var denyGate = new HarnessHostActivationGate(store, (_, _) =>
                Task.FromResult(new HarnessActivationDecision(false, "Hold for review.")));
            var denied = await denyGate.RequestActivationAsync(campaignPlan.Id, candidate, result.Evaluation, result.Delivery);
            rejectedOk = !denied.Activated && (await store.GetActiveAsync("billing-agent"))!.Revision == 1;

            var allowGate = new HarnessHostActivationGate(store, (_, _) =>
                Task.FromResult(new HarnessActivationDecision(true, "Approved after live holdout verification.")));
            var approved = await allowGate.RequestActivationAsync(campaignPlan.Id, candidate, result.Evaluation, result.Delivery);
            approvedOk = approved.Activated && approved.Activation?.Revision == 2;

            var oldReopened = await store.BindSessionAsync("live-old-session", "billing-agent");
            var newSession = await store.BindSessionAsync("live-new-session", "billing-agent");
            var rolled = await store.RollbackAsync("billing-agent", 2, "Rollback verification");
            isolationAndRollbackOk = oldReopened.Binding.Version == oldSession.Binding.Version
                && newSession.Binding.Version == candidate
                && rolled.Revision == 3 && rolled.Version == v1Ver;
        }

        return new
        {
            stage = result.Stage,
            outcome = result.Evaluation?.Outcome.ToString(),
            reason = result.Reason,
            taskExecutions = result.Evaluation?.TaskExecutions,
            knownTokens = result.Evaluation?.KnownTokens,
            packageHash = result.Delivery?.PackageHash,
            deliveryLocation = result.Delivery?.Location,
            hostGateRejectionPreservedRev1 = rejectedOk,
            hostGateApprovalActivatedRev2 = approvedOk,
            sessionIsolationAndRollbackRev3 = isolationAndRollbackOk,
            elapsedSeconds = Math.Round(clock.Elapsed.TotalSeconds, 2)
        };
    }

    private static async Task<object> RunM3Async(string root, IChatClient client)
    {
        var repo = Path.Combine(root, "sdk-repo");
        Directory.CreateDirectory(repo);

        await File.WriteAllTextAsync(Path.Combine(repo, "DurationFormatter.cs"), """
            namespace MetricsSdk;

            public static class DurationFormatter
            {
                public static string FormatMilliseconds(long ms)
                {
                    if (ms < 1000) return $"{ms}ms";
                    var seconds = ms / 1000;
                    return $"{seconds}s";
                }
            }
            """);

        await File.WriteAllTextAsync(Path.Combine(repo, "Program.cs"), """
            using MetricsSdk;

            if (args is ["case", var caseId])
            {
                var (input, expected) = caseId switch
                {
                    "dev-1" => (1500L, "1.5s"),
                    "dev-2" => (65_000L, "1m 5s"),
                    "val-1" => (3_661_000L, "1h 1m 1s"),
                    "val-2" => (-2500L, "-2.5s"),
                    _ => throw new ArgumentException(caseId)
                };
                var actual = DurationFormatter.FormatMilliseconds(input);
                if (actual != expected) { Console.Error.WriteLine($"{caseId}: expected '{expected}', got '{actual}'"); return 1; }
                Console.WriteLine($"{caseId}: {actual}");
                return 0;
            }

            var cases = new (string Id, long Ms, string Expected)[]
            {
                ("zero", 0, "0ms"),
                ("subsec", 450, "450ms"),
                ("exact-sec", 2000, "2s"),
                ("frac-sec", 1500, "1.5s"),
                ("min-sec", 65_000, "1m 5s"),
                ("hour-min-sec", 3_661_000, "1h 1m 1s"),
                ("neg-subsec", -250, "-250ms"),
                ("neg-frac", -2500, "-2.5s"),
                ("neg-min", -65_000, "-1m 5s")
            };
            var bad = 0;
            foreach (var (id, ms, expected) in cases)
            {
                var actual = DurationFormatter.FormatMilliseconds(ms);
                if (actual != expected) { Console.Error.WriteLine($"FAIL {id} ({ms}): expected '{expected}', got '{actual}'"); bad++; }
            }
            if (bad > 0) return 1;
            Console.WriteLine("ALL 9 DURATION TESTS PASS");
            return 0;
            """);

        await File.WriteAllTextAsync(Path.Combine(repo, ".gitignore"), "bin/\nobj/\n");
        await File.WriteAllTextAsync(Path.Combine(repo, "MetricsSdk.csproj"), """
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

        var commit = await InitGitAsync(repo, "initial duration formatter");
        var prebuild = await ExecAsync(repo, "dotnet", "build", "MetricsSdk.csproj", "-c", "Release", "--nologo", "-v", "quiet");
        if (prebuild.Code != 0) throw new InvalidOperationException("M3 fixture failed initial build: " + prebuild.Output);
        var patchPlan = new SdkPatchValidationPlan(repo, commit, ["DurationFormatter.cs"],
        [
            new("build", "dotnet", ["build", "MetricsSdk.csproj", "-c", "Release", "--nologo", "-v", "quiet"], TimeoutSeconds: 90),
            new("regression", "dotnet", ["run", "--project", "MetricsSdk.csproj", "-c", "Release", "--no-build"], BaselineExpectedExitCode: 1, TimeoutSeconds: 60)
        ]);

        // Create two real committed sessions with negative feedback to trigger AutoHarnessOrchestrator clustering
        var sessionsDir = Path.Combine(root, "sessions");
        Directory.CreateDirectory(sessionsDir);
        async Task<(JsonlAgentStore Store, JsonlMessageFeedbackStore Feedback)> MakeSession(string id, string prompt, string note)
        {
            var store = await JsonlAgentStore.OpenAsync(Path.Combine(sessionsDir, id + ".jsonl"), id);
            await store.CommitAsync(new(0, StoreRecordKind.UserInput, JsonSerializer.SerializeToElement(prompt)));
            await store.CommitAsync(new(0, StoreRecordKind.ModelResponse, JsonSerializer.SerializeToElement(new { text = "Checked duration formatting." })));
            await store.CommitAsync(new(0, StoreRecordKind.ToolCallStarted, JsonSerializer.SerializeToElement(new { id = "c1", tool = "check", mayHaveIrreversibleEffects = false })));
            await store.CommitAsync(new(0, StoreRecordKind.ToolCallCompleted, JsonSerializer.SerializeToElement(new { id = "c1", tool = "check", outcome = "Failed", content = "CS0000 build/test failed; token sk-liveprobe9876543210abcd" })));
            await store.CommitAsync(new(0, StoreRecordKind.RunFinished, JsonSerializer.SerializeToElement(new { outcome = "Completed" })));
            var fb = new JsonlMessageFeedbackStore(Path.Combine(sessionsDir, id + ".feedback"));
            await fb.PutAsync(new(2, FeedbackRating.Negative, note, FeedbackCategory.TaskResult));
            return (store, fb);
        }

        var s1 = await MakeSession("live-m3-s1", "Fix fractional and minute duration formatting in DurationFormatter.cs", "Test failed with secret sk-liveprobe9876543210abcd");
        var s2 = await MakeSession("live-m3-s2", "Fix negative and hour duration formatting in DurationFormatter.cs", "Regression check exited 1");

        MetaHarnessResult? capturedMeta = null;
        var handlerCalls = 0;
        var clock = Stopwatch.StartNew();

        await using (s1.Store) using (s1.Feedback)
        await using (s2.Store) using (s2.Feedback)
        {
            var metaRoot = Path.Combine(root, "meta");
            var deliveryDir = Path.Combine(root, "meta-delivery");
            var orchestrator = new AutoHarnessOrchestrator(
                Path.Combine(root, "orchestrator"),
                new EvidenceHarnessDiagnoser(),
                sdkHandler: async (order, ct) =>
                {
                    handlerCalls++;
                    if (order.FailureSummaries.Any(x => x.Contains("sk-liveprobe9876543210abcd", StringComparison.Ordinal)))
                        throw new InvalidDataException("Secret was not redacted in FailureSummaries!");

                    var meta = new MetaHarnessCampaign(metaRoot, client, Usage.Measure);
                    var behaviorPlan = new MetaBehaviorPlan(
                        "live-meta-holdout-v1",
                        [new("dev-1", "1500ms -> 1.5s"), new("dev-2", "65000ms -> 1m 5s")],
                        [new("val-1", "3661000ms -> 1h 1m 1s"), new("val-2", "-2500ms -> -2.5s")],
                        new HarnessPromotionPolicy { MinimumDevelopmentQualityGain = 0.05m, MaximumDurationRatio = 2.0m, MaximumTokenRatio = 1.25m, RequireCostMetrics = false });

                    capturedMeta = await meta.RunAsync(
                        "live-meta-duration",
                        patchPlan,
                        new Dictionary<string, string> { ["regression"] = string.Join("\n", order.FailureSummaries) },
                        behaviorPlan,
                        new LiveDurationCloneEvaluator(),
                        new AgenticPatchOptions { MaxTokens = 100_000, MaxToolRounds = 20, MaxCheckRuns = 16, Timeout = TimeSpan.FromMinutes(5) },
                        new LocalMetaDraftDelivery(deliveryDir),
                        ct);

                    return new HarnessClusterOutcome(order.ClusterId, order.Cluster.Route, order.Cluster.Signal,
                        capturedMeta.Stage, capturedMeta.Reason, DeliveryLocation: deliveryDir);
                });

            var policy = new AutoHarnessPolicy("live-m3-policy-v1");
            var sources = new AutoHarnessSessionSource[] { new(s1.Store, s1.Feedback), new(s2.Store, s2.Feedback) };
            var firstRun = await orchestrator.RunOnceAsync(sources, policy);
            var secondRun = await orchestrator.RunOnceAsync(sources, policy);
            clock.Stop();

            return new
            {
                firstStage = firstRun.Dispatched.SingleOrDefault()?.Stage,
                secondStage = secondRun.Dispatched.SingleOrDefault()?.Stage,
                deduplicated = handlerCalls == 1 && secondRun.Dispatched.SingleOrDefault()?.Stage == "AlreadyProcessed",
                clusters = firstRun.Schedule.Aggregates.Clusters.Count,
                metaStage = capturedMeta?.Stage,
                metaReason = capturedMeta?.Reason,
                agenticRequests = capturedMeta?.Agentic.ModelRequests,
                agenticCheckRuns = capturedMeta?.Agentic.CheckRuns,
                agenticTokens = capturedMeta?.Agentic.Usage.Tokens,
                patchHash = capturedMeta?.Draft?.PatchHash,
                behavior = capturedMeta?.Behavior,
                elapsedSeconds = Math.Round(clock.Elapsed.TotalSeconds, 2)
            };
        }
    }

    private static async Task<string> InitGitAsync(string repo, string message)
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
            var r = await ExecAsync(repo, "git", args);
            if (r.Code != 0) throw new InvalidOperationException($"git {args[0]} failed: {r.Output}");
        }
        return (await ExecAsync(repo, "git", "rev-parse", "HEAD")).Output.Trim();
    }

    private static async Task<(int Code, string Output)> ExecAsync(string cwd, string exe, params string[] args)
    {
        var start = new ProcessStartInfo(exe) { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await stdout + await stderr);
    }

    private sealed class LiveBillingPluginEvaluator(string packagesDir, IChatClient model) : IHarnessBundleEvaluator
    {
        private static readonly Dictionary<string, string> ExpectedTotals = new(StringComparer.Ordinal)
        {
            ["dev-1"] = "9180",
            ["dev-2"] = "321",
            ["val-1"] = "1072",
            ["val-2"] = "505"
        };

        public async Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest request, CancellationToken ct)
        {
            var session = HarnessPluginRuntime.CreateEvaluationSession(request);
            var ext = session.ExecutionExtension ?? throw new InvalidDataException("Missing plugin reference.");
            await using var loaded = await LoadedHarnessPlugin.LoadAsync(packagesDir, ext, ct);

            var expected = ExpectedTotals[request.Task.Id];
            var metered = new CountingClient(model);
            var runtime = session.CreateRuntimeWithPlugin(loaded, metered, [], new Approve());
            var agentReq = new AgentRunRequest(session.Binding.SessionId, "t-" + request.TrialId, [], request.Task.Prompt, 6);
            var sw = Stopwatch.StartNew();
            var sb = new StringBuilder();
            var outcome = AgentRunOutcome.Failed;
            var toolSucceeded = false;
            await foreach (var ev in runtime.RunAsync(agentReq, ct))
            {
                if (ev is AgentEvent.TextDelta d) sb.Append(d.Text);
                if (ev is AgentEvent.ToolCallCompleted c && c.Result.ToolId == "calc_invoice" && c.Result.Outcome == ToolCallOutcome.Succeeded)
                    toolSucceeded = true;
                if (ev is AgentEvent.RunFinished f) outcome = f.Outcome;
            }
            sw.Stop();
            var nativeText = sb.ToString();
            var hostPassed = toolSucceeded && nativeText.Contains(expected, StringComparison.Ordinal);
            var hostCheck = new HarnessCheckResult("host-invoice-exact", hostPassed, "host-" + request.TrialId);
            var completion = await session.EvaluateCompletionWithPluginAsync(loaded, agentReq, outcome, nativeText, [hostCheck], ct);

            return new HarnessTaskEvaluation(
                Completed: outcome == AgentRunOutcome.Completed && metered.Tokens > 0,
                Passed: completion.Accepted,
                Checks: completion.Checks,
                Metrics: new HarnessTaskMetrics(completion.Accepted ? 1m : 0m, (decimal)sw.Elapsed.TotalSeconds,
                    new HarnessResourceUsage(metered.Tokens, null, "PLAN")),
                Feedback: completion.Accepted ? $"Matched expected totalCents {expected}." :
                    $"Expected totalCents {expected} from calc_invoice; model replied: {nativeText[..Math.Min(160, nativeText.Length)]}",
                EvidenceId: "ev-" + request.TrialId);
        }
    }

    private sealed class CountingClient(IChatClient inner) : IChatClient
    {
        public long Tokens { get; private set; }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default) =>
            inner.GetResponseAsync(messages, options, ct);
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            UsageDetails? usage = null;
            await foreach (var u in inner.GetStreamingResponseAsync(messages, options, ct))
            {
                foreach (var c in u.Contents.OfType<UsageContent>()) usage = c.Details;
                yield return u;
            }
            if (usage != null) Tokens += Usage.Measure(usage).Tokens ?? 0;
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => inner.GetService(serviceType, serviceKey);
        public void Dispose() { }
    }

    private sealed class LiveDurationCloneEvaluator : IMetaBehaviorEvaluator
    {
        public async Task<MetaBehaviorEvaluationResult> EvaluateAsync(MetaBehaviorEvaluationRequest request, CancellationToken ct)
        {
            var evals = new List<HarnessTaskEvaluation>();
            foreach (var task in request.Tasks)
            {
                var sw = Stopwatch.StartNew();
                var run = await ExecAsync(request.WorkspaceDirectory, "dotnet", "run", "--project", "MetricsSdk.csproj", "-c", "Release", "--no-build", "--", "case", task.Id);
                sw.Stop();
                var passed = run.Code == 0;
                evals.Add(new HarnessTaskEvaluation(
                    Completed: true,
                    Passed: passed,
                    Checks: [new HarnessCheckResult("duration-case", passed, $"{request.Phase}-{request.Side}-{task.Id}")],
                    Metrics: new HarnessTaskMetrics(passed ? 1m : 0m, Math.Max(0.01m, (decimal)sw.Elapsed.TotalSeconds),
                        new HarnessResourceUsage(100, null, "PLAN")),
                    Feedback: passed ? run.Output.Trim() : run.Output.Trim(),
                    EvidenceId: $"ev-{request.Phase}-{request.Side}-{task.Id}"));
            }
            return new MetaBehaviorEvaluationResult(evals);
        }
    }
}
