using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Dougong.Agent;
using Dougong.Ai;
using Dougong.Cli.Terminal;
using Dougong.Evolution;

namespace Dougong.Cli;

/// <summary>
/// Full CLI control plane for Auto Harness (E1–E4): status, redacted work orders,
/// local or grounded-LLM diagnosis, Meta tournament execution, gated activation approval/rejection,
/// and atomic bundle rollback.
/// </summary>
internal static class AutoHarnessCli
{
    private const string DefaultPolicyId = "cli-auto-harness-v1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly JsonSerializerOptions IndentedJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    internal sealed record PendingActivationProposal(
        string ProposalId,
        string CampaignId,
        string BundleName,
        HarnessBundleVersion Candidate,
        HarnessEvolutionResult Evaluation,
        HarnessDeliveryReceipt? Delivery,
        DateTimeOffset CreatedAtUtc);

    internal static bool Handles(string command) => command is
        "status" or "work-orders" or "diagnose" or "run-app" or "run-meta" or "approve" or "reject" or "rollback";

    internal static void PrintHelp()
    {
        Output.Line("dougong harness 子命令：");
        Output.Line("  status      [--root DIR] [--json]                         查看监控状态、活动包、聚类与反思汇总");
        Output.Line("  work-orders [--root DIR] [--json]                         列出脱敏待审工单、认领状态与待批激活提案");
        Output.Line("  diagnose    --sessions DIR [--root DIR] [--llm] [--json]  运行证据/语义归因诊断与跨会话聚类");
        Output.Line("  run-app     --repo DIR --allowed F1,F2 --test-cmd CMD --artifact-dir REL --entry DLL --artifacts F1,F2 --bundle NAME --failure TEXT [--build-cmd CMD] [--root DIR] [--in-process] [--json]");
        Output.Line("                                                            运行应用层 agent-plugin.v1 两克隆补丁校验与隔离冒烟，登记不可直接激活的评审制品（不激活基线；需独立留出集评测后方可审批）");
        Output.Line("  run-meta    --repo DIR --check CMD --allowed F1,F2 --failure TEXT [--root DIR] [--candidates K] [--github-pr OWNER/REPO] [--json]");
        Output.Line("                                                            运行多候选 Meta Harness 锦标赛并交付草稿/PR");
        Output.Line("  approve     --proposal ID --reason TEXT [--root DIR]      通过 HarnessHostActivationGate 批准激活提案");
        Output.Line("  reject      --proposal ID --reason TEXT [--root DIR]      拒绝激活提案并记录原因");
        Output.Line("  rollback    --bundle NAME --reason TEXT [--root DIR]      对活动 bundle 执行原子回滚");
        Output.Line();
        Output.Line("包清单与归档子命令（保留向后兼容）：");
        Output.Line("  export|reserve ROOT FILE.nupkg | watch|once ROOT | verify ROOT [SHA256] | backup ROOT BACKUP_DIR | restore BACKUP_DIR NEW_ROOT SHA256");
    }

    internal static async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h")
        {
            PrintHelp();
            return 0;
        }

        var sub = args[0];
        var rest = args[1..];
        var asJson = rest.Contains("--json");
        var root = Path.GetFullPath(GetOption(rest, "--root") ?? DefaultHarnessRoot());

        try
        {
            return sub switch
            {
                "status" => await RunStatusAsync(root, asJson, ct).ConfigureAwait(false),
                "work-orders" => await RunWorkOrdersAsync(root, asJson, ct).ConfigureAwait(false),
                "diagnose" => await RunDiagnoseAsync(root, rest, asJson, ct).ConfigureAwait(false),
                "run-app" => await RunAppAsync(root, rest, asJson, ct).ConfigureAwait(false),
                "run-meta" => await RunMetaAsync(root, rest, asJson, ct).ConfigureAwait(false),
                "approve" => await RunDecisionAsync(root, rest, approved: true, asJson, ct).ConfigureAwait(false),
                "reject" => await RunDecisionAsync(root, rest, approved: false, asJson, ct).ConfigureAwait(false),
                "rollback" => await RunRollbackAsync(root, rest, asJson, ct).ConfigureAwait(false),
                _ => UsageError($"未知子命令：{sub}")
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return 130;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"harness {sub}: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    private static string DefaultHarnessRoot() =>
        Path.Combine(DougongHome.Root, "auto-harness");

    private static async Task<int> RunStatusAsync(string root, bool asJson, CancellationToken ct)
    {
        var storeDir = Path.Combine(root, "store");
        var activeBundles = new List<object>();
        if (Directory.Exists(storeDir))
        {
            var store = new HarnessBundleStore(storeDir);
            var activeDir = Path.Combine(storeDir, "active");
            if (Directory.Exists(activeDir))
            {
                foreach (var file in Directory.EnumerateFiles(activeDir, "*.json").Order(StringComparer.Ordinal))
                {
                    var name = Path.GetFileNameWithoutExtension(file);
                    var active = await store.GetActiveAsync(name, ct).ConfigureAwait(false);
                    if (active is not null)
                    {
                        activeBundles.Add(new
                        {
                            name,
                            revision = active.Revision,
                            hash = active.Version.ContentHash[..Math.Min(12, active.Version.ContentHash.Length)],
                            reason = active.Reason,
                            changedAt = active.ChangedAt
                        });
                    }
                }
            }
        }

        var clustersDir = Path.Combine(root, "clusters");
        var clusterCount = Directory.Exists(clustersDir) ? Directory.GetDirectories(clustersDir).Length : 0;
        var stagedCount = Directory.Exists(Path.Combine(root, "intake", "staged"))
            ? Directory.EnumerateFiles(Path.Combine(root, "intake", "staged"), "*.json", SearchOption.AllDirectories).Count()
            : 0;
        var proposalsCount = Directory.Exists(Path.Combine(root, "proposals"))
            ? Directory.EnumerateFiles(Path.Combine(root, "proposals"), "*.json")
                .Count(p => !p.EndsWith(".decision.json", StringComparison.OrdinalIgnoreCase))
            : 0;
        var reflectionsCount = Directory.Exists(Path.Combine(root, "reflections"))
            ? Directory.EnumerateFiles(Path.Combine(root, "reflections"), "*.json").Count()
            : 0;

        var summary = new
        {
            root,
            isolationDefault = HarnessPluginIsolationMode.OutOfProcessWorker.ToString(),
            extensionContract = HarnessExtensionContracts.AgentPlugin,
            activationGate = "host-approval-required",
            activeBundles,
            clusters = clusterCount,
            stagedWorkOrders = stagedCount,
            pendingProposals = proposalsCount,
            reflectionScopes = reflectionsCount
        };

        if (asJson)
        {
            Output.Line(JsonSerializer.Serialize(summary, IndentedJson));
            return 0;
        }

        Output.Line($"Auto Harness Root: {root}");
        Output.Line($"  默认隔离模式：{summary.isolationDefault} ({summary.extensionContract})");
        Output.Line($"  激活门禁：{summary.activationGate}");
        Output.Line($"  活动 Bundle：{activeBundles.Count} | 聚类认领：{clusterCount} | 待审工单：{stagedCount} | 待批提案：{proposalsCount} | 反思作用域：{reflectionsCount}");
        return 0;
    }

    private static async Task<int> RunWorkOrdersAsync(string root, bool asJson, CancellationToken ct)
    {
        var staged = new List<JsonElement>();
        var stagedDir = Path.Combine(root, "intake", "staged");
        if (Directory.Exists(stagedDir))
        {
            foreach (var file in Directory.EnumerateFiles(stagedDir, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                using var doc = JsonDocument.Parse(await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false));
                staged.Add(doc.RootElement.Clone());
            }
        }

        var proposals = new List<PendingActivationProposal>();
        var propDir = Path.Combine(root, "proposals");
        if (Directory.Exists(propDir))
        {
            foreach (var file in Directory.EnumerateFiles(propDir, "*.json").Order(StringComparer.Ordinal))
            {
                if (file.EndsWith(".decision.json", StringComparison.OrdinalIgnoreCase)) continue;
                var decisionFile = Path.ChangeExtension(file, null) + ".decision.json";
                if (File.Exists(decisionFile)) continue;
                var p = JsonSerializer.Deserialize<PendingActivationProposal>(await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false), Json);
                if (p is not null) proposals.Add(p);
            }
        }

        var payload = new { root, stagedWorkOrders = staged, pendingProposals = proposals };
        if (asJson)
        {
            Output.Line(JsonSerializer.Serialize(payload, IndentedJson));
            return 0;
        }

        Output.Line($"待审工单：{staged.Count} 条");
        foreach (var item in staged)
        {
            var id = item.TryGetProperty("clusterId", out var c) ? c.GetString() : "?";
            var lane = item.TryGetProperty("lane", out var l) ? l.GetString() : "?";
            var signal = item.TryGetProperty("signal", out var s) ? s.GetString() : "?";
            Output.Line($"  - [{lane}] {id?[..Math.Min(12, id.Length)]} | {signal}");
        }
        Output.Line($"待批激活提案/评审制品：{proposals.Count} 条");
        foreach (var p in proposals)
        {
            var activatable = p.Evaluation.Outcome is HarnessEvolutionOutcome.ValidatedCandidate or HarnessEvolutionOutcome.Promoted;
            Output.Line($"  - {p.ProposalId} | bundle={p.BundleName} | outcome={p.Evaluation.Outcome} | activatable={(activatable ? "yes" : "no")} | candidate={p.Candidate.ContentHash[..Math.Min(12, p.Candidate.ContentHash.Length)]}");
        }
        return 0;
    }

    private static async Task<int> RunDiagnoseAsync(string root, string[] args, bool asJson, CancellationToken ct)
    {
        var sessionsDir = Path.GetFullPath(GetOption(args, "--sessions") ?? DougongHome.SessionsDirectory);
        if (!Directory.Exists(sessionsDir))
            return UsageError($"会话目录不存在：{sessionsDir}");

        var useLlm = args.Contains("--llm");
        IHarnessDiagnoser diagnoser = new EvidenceHarnessDiagnoser();
        IDisposable? disposableClient = null;
        HttpClient? httpClient = null;
        try
        {
            if (useLlm)
            {
                var err = ChatClientFactory.TryResolve(null, out var catalog, out _);
                if (err is not null || catalog is null)
                    return UsageError($"启用 --llm 诊断需要有效的 provider 配置：{err ?? "未配置"}");
                httpClient = OutboundHttp.Create(Log.Warning);
                var client = ChatClientFactory.Create(catalog.Selected, httpClient);
                disposableClient = client as IDisposable;
                diagnoser = new GroundedLlmHarnessDiagnoser(client);
            }

            Directory.CreateDirectory(root);
            var intakeRoot = Path.Combine(root, "intake");
            var orchestrator = new AutoHarnessOrchestrator(
                root,
                diagnoser,
                applicationHandler: (order, token) => StageClusterAsync(intakeRoot, "application", order, token),
                sdkHandler: (order, token) => StageClusterAsync(intakeRoot, "sdk", order, token));

            var sources = new List<AutoHarnessSessionSource>();
            var feedbackStores = new List<JsonlMessageFeedbackStore>();
            try
            {
                foreach (var fbPath in Directory.EnumerateFiles(sessionsDir, "*" + JsonlMessageFeedbackStore.Suffix).Order(StringComparer.Ordinal))
                {
                    var jsonlPath = fbPath[..^JsonlMessageFeedbackStore.Suffix.Length];
                    if (!File.Exists(jsonlPath)) continue;
                    var sessionId = Path.GetFileNameWithoutExtension(jsonlPath);
                    var records = await ReadJsonlSnapshotAsync(jsonlPath, ct).ConfigureAwait(false);
                    if (records.Count == 0) continue;
                    var fbStore = new JsonlMessageFeedbackStore(fbPath);
                    feedbackStores.Add(fbStore);
                    sources.Add(new AutoHarnessSessionSource(new SnapshotAgentStore(sessionId, records), fbStore));
                }

                var result = await orchestrator.RunOnceAsync(
                    sources,
                    new AutoHarnessPolicy(useLlm ? DefaultPolicyId + "-llm" : DefaultPolicyId),
                    new AutoHarnessOrchestratorOptions(),
                    ct).ConfigureAwait(false);

                await WriteAtomicJsonAsync(Path.Combine(intakeRoot, "aggregate.json"), result.Schedule.Aggregates, ct).ConfigureAwait(false);
                await WriteAtomicJsonAsync(Path.Combine(intakeRoot, "orchestration.json"), new
                {
                    diagnoser = useLlm ? "GroundedLlmHarnessDiagnoser" : "EvidenceHarnessDiagnoser",
                    activationGate = "host-approval-required",
                    extensionContract = HarnessExtensionContracts.AgentPlugin,
                    dispatched = result.Dispatched
                }, ct).ConfigureAwait(false);

                if (asJson)
                {
                    Output.Line(JsonSerializer.Serialize(new
                    {
                        root,
                        sessionsScanned = sources.Count,
                        workItems = result.Schedule.Stats.WorkItems,
                        clusters = result.Schedule.Stats.Clusters,
                        dispatched = result.Dispatched
                    }, IndentedJson));
                }
                else
                {
                    Output.Line($"诊断完成（{(useLlm ? "语义+规则" : "纯规则")}）：扫描会话 {sources.Count}，工作项 {result.Schedule.Stats.WorkItems}，跨会话聚类 {result.Schedule.Stats.Clusters}，派发工单 {result.Dispatched.Count}。");
                }
                return 0;
            }
            finally
            {
                foreach (var s in feedbackStores) s.Dispose();
            }
        }
        finally
        {
            disposableClient?.Dispose();
            httpClient?.Dispose();
        }
    }

    private static async Task<int> RunAppAsync(string root, string[] args, bool asJson, CancellationToken ct)
    {
        var repo = GetOption(args, "--repo");
        var allowedCsv = GetOption(args, "--allowed");
        var buildCmd = GetOption(args, "--build-cmd");
        var testCmd = GetOption(args, "--test-cmd");
        var artifactDir = GetOption(args, "--artifact-dir");
        var entryPoint = GetOption(args, "--entry");
        var artifactsCsv = GetOption(args, "--artifacts");
        var bundleName = GetOption(args, "--bundle");
        var failureDesc = GetOption(args, "--failure");
        var campaignId = GetOption(args, "--cluster") ?? ("app-" + DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss"));
        var inProcess = args.Contains("--in-process");

        if (string.IsNullOrWhiteSpace(repo) || string.IsNullOrWhiteSpace(allowedCsv)
            || string.IsNullOrWhiteSpace(testCmd) || string.IsNullOrWhiteSpace(artifactDir)
            || string.IsNullOrWhiteSpace(entryPoint) || string.IsNullOrWhiteSpace(artifactsCsv)
            || string.IsNullOrWhiteSpace(bundleName) || string.IsNullOrWhiteSpace(failureDesc))
            return UsageError("run-app 需要 --repo、--allowed、--test-cmd、--artifact-dir、--entry、--artifacts、--bundle 与 --failure 参数。");
        if (!IsSafeIdentifier(campaignId) || !IsSafeIdentifier(bundleName))
            return UsageError("--cluster 与 --bundle 仅允许字母、数字、点、横杠与下划线（禁止路径穿越）。");
        if (Path.IsPathRooted(artifactDir))
            return UsageError("--artifact-dir 必须是候选克隆内的相对路径。");

        var fullRepo = Path.GetFullPath(repo);
        var head = await RunGitHeadAsync(fullRepo, ct).ConfigureAwait(false);
        var allowed = allowedCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var artifactFiles = artifactsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var testParts = SplitCommandLine(testCmd);
        if (testParts.Count == 0) return UsageError("--test-cmd 不能为空。");

        var checks = new List<SdkRepositoryCheck>();
        if (!string.IsNullOrWhiteSpace(buildCmd))
        {
            var buildParts = SplitCommandLine(buildCmd);
            if (buildParts.Count > 0)
                checks.Add(new("build", buildParts[0], buildParts.Skip(1).ToArray(), BaselineExpectedExitCode: 0, CandidateExpectedExitCode: 0, TimeoutSeconds: 120));
        }
        checks.Add(new("regression", testParts[0], testParts.Skip(1).ToArray(), BaselineExpectedExitCode: 1, CandidateExpectedExitCode: 0, TimeoutSeconds: 120));

        var err = ChatClientFactory.TryResolve(null, out var catalog, out _);
        if (err is not null || catalog is null)
            return UsageError($"run-app 需要有效的 provider 配置：{err ?? "未配置"}");

        using var http = OutboundHttp.Create(Log.Warning);
        var client = ChatClientFactory.Create(catalog.Selected, http);
        using var disposableClient = client as IDisposable;

        var store = new HarnessBundleStore(Path.Combine(root, "store"));
        var packagesDir = Path.Combine(root, "packages");
        Directory.CreateDirectory(packagesDir);
        var existingActive = await store.GetActiveAsync(bundleName, ct).ConfigureAwait(false);
        HarnessBundle baseBundle;
        HarnessBundleVersion baseVersion;
        if (existingActive is not null)
        {
            baseVersion = existingActive.Version;
            baseBundle = await store.ReadAsync(baseVersion, ct).ConfigureAwait(false);
        }
        else
        {
            baseBundle = new HarnessBundle(bundleName, [
                new(HarnessAssetKind.SystemPrompt, "main", "Use verified plugin capabilities faithfully."),
                new(HarnessAssetKind.ContextPolicy, "context", JsonSerializer.Serialize(new HarnessContextPolicy(128_000, 4096), Json)),
                new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy([]), Json)),
                new(HarnessAssetKind.CompletionCheck, "checks", JsonSerializer.Serialize(new HarnessCompletionPolicy(["plugin_probe"]), Json))
            ]);
            // Import only: never activate a seed baseline without explicit host approval.
            baseVersion = await store.ImportAsync(baseBundle, ct).ConfigureAwait(false);
        }

        var patchPlan = new SdkPatchValidationPlan(fullRepo, head, allowed, checks) { RequireObservedImprovement = true };
        var ledger = new HarnessReflectionLedger(Path.Combine(root, "reflections"));
        var workRoot = Path.Combine(root, "app-campaigns", campaignId);
        var agentic = new AgenticPatchCampaign(
            client,
            new SdkPatchValidator(Path.Combine(workRoot, "patches")),
            u => new HarnessResourceUsage((u.InputTokenCount ?? 0) + (u.OutputTokenCount ?? 0), 0m, "USD"));

        var patchResult = await agentic.RunTournamentAsync(
            patchPlan,
            new Dictionary<string, string> { ["regression"] = failureDesc },
            new HarnessTournamentOptions { CandidateCount = 1, TotalMaxTokens = 160_000 },
            ledger,
            new AgenticPatchOptions { MaxTokens = 160_000, MaxToolRounds = 16, ReflectionScopeKey = $"app:{bundleName}" },
            ct: ct).ConfigureAwait(false);

        if (patchResult.Winner?.Validation is not { Outcome: SdkPatchValidationOutcome.ReviewReady, ImprovementObserved: true } val)
        {
            var failPayload = new { campaignId, stage = "PatchRejected", reason = patchResult.Reason };
            if (asJson) Output.Line(JsonSerializer.Serialize(failPayload, IndentedJson));
            else Output.Line($"App 插件战役 {campaignId} 未通过两克隆校验：{patchResult.Reason}");
            return 1;
        }

        var candidateRoot = Path.GetFullPath(Path.Combine(val.Directory, "candidate"));
        var builtArtifacts = ResolveConfinedDirectory(candidateRoot, artifactDir);
        var extRef = await HarnessExtensionPackages.CreateAsync(
            builtArtifacts, entryPoint, artifactFiles, packagesDir,
            HarnessExtensionContracts.AgentPlugin, ct).ConfigureAwait(false);

        // Smoke-load the packaged plugin in the selected isolation mode (OutOfProcessWorker by default)
        var probeCtx = new HarnessPluginContext($"probe-{campaignId}", bundleName, baseVersion.ContentHash, extRef.PackageHash);
        string pluginName;
        string[] discoveredToolIds;
        int? workerPid = null;
        if (inProcess)
        {
            await using var loaded = await LoadedHarnessPlugin.LoadAsync(packagesDir, extRef, ct).ConfigureAwait(false);
            pluginName = loaded.Plugin.Name;
            discoveredToolIds = (loaded.Plugin.CreateTools(probeCtx) ?? []).Where(t => t is not null).Select(t => t.Descriptor.Id).Distinct(StringComparer.Ordinal).ToArray();
        }
        else
        {
            await using var isolated = await IsolatedHarnessPlugin.StartAsync(
                packagesDir, extRef, probeCtx, new IsolatedPluginOptions { CallTimeout = TimeSpan.FromSeconds(15) }, ct).ConfigureAwait(false);
            pluginName = isolated.PluginName;
            discoveredToolIds = isolated.CreateProxyTools().Select(t => t.Descriptor.Id).Distinct(StringComparer.Ordinal).ToArray();
            workerPid = isolated.WorkerProcessId;
        }
        var toolCount = discoveredToolIds.Length;

        var candidateAssets = new List<HarnessAssetChange>
        {
            new(HarnessAssetKind.ExecutionExtension, "execution", JsonSerializer.Serialize(extRef, Json))
        };
        if (existingActive is null && discoveredToolIds.Length > 0)
            candidateAssets.Add(new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy(discoveredToolIds), Json)));
        var candBundle = HarnessBundleCompiler.Apply(baseBundle, new HarnessChangeProposal(
            patchResult.Winner.Hypothesis ?? $"Executable plugin update ({campaignId})", [], candidateAssets));
        var candVersion = await store.ImportAsync(candBundle, ct).ConfigureAwait(false);
        // Two-clone patch verification + smoke-load is NOT an independent behavior/holdout evaluation.
        // Record IncompleteEvaluation so HarnessHostActivationGate rejects activation until real evaluation runs.
        var eval = new HarnessEvolutionResult(
            campaignId,
            HarnessEvolutionOutcome.IncompleteEvaluation,
            baseVersion,
            candVersion,
            0,
            1,
            patchResult.TotalUsage.Tokens ?? 0,
            patchResult.TotalUsage.Cost ?? 0m,
            $"Two-clone patch checks and {(inProcess ? "InProcessCollectible" : "OutOfProcessWorker")} smoke-load passed (plugin={pluginName}, tools={toolCount}), but independent behavior/holdout evaluation has not been executed; non-activatable review artifact only.");

        var proposal = new PendingActivationProposal(
            campaignId, campaignId, bundleName, candVersion, eval, null, DateTimeOffset.UtcNow);
        var propPath = Path.Combine(root, "proposals", campaignId + ".json");
        await WriteAtomicJsonAsync(propPath, proposal, ct).ConfigureAwait(false);

        var okPayload = new
        {
            campaignId,
            stage = "ReviewArtifactReady",
            proposalId = campaignId,
            bundleName,
            candidateHash = candVersion.ContentHash,
            evaluationOutcome = eval.Outcome.ToString(),
            activatable = false,
            baselineActivated = false,
            pluginName,
            toolCount,
            isolationMode = inProcess ? "InProcessCollectible" : "OutOfProcessWorker",
            workerPid,
            activated = false,
            nextStep = "需先通过 ExecutableHarnessCampaign / HarnessEvolutionEngine 完成独立行为与留出集评测并产出 ValidatedCandidate，方可提交 HarnessHostActivationGate 审批激活。"
        };
        if (asJson) Output.Line(JsonSerializer.Serialize(okPayload, IndentedJson));
        else Output.Line($"App 插件战役 {campaignId} 已通过两克隆补丁校验与隔离冒烟，并登记不可直接激活的评审制品（plugin={pluginName}, tools={toolCount}, mode={okPayload.isolationMode}, outcome={okPayload.evaluationOutcome}）。{okPayload.nextStep}");
        return 0;
    }

    private static async Task<int> RunMetaAsync(string root, string[] args, bool asJson, CancellationToken ct)
    {
        var repo = GetOption(args, "--repo");
        var checkCmd = GetOption(args, "--check");
        var allowedCsv = GetOption(args, "--allowed");
        var failureDesc = GetOption(args, "--failure");
        var clusterId = GetOption(args, "--cluster") ?? ("meta-" + DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss"));
        var candidates = int.TryParse(GetOption(args, "--candidates"), out var k) ? k : 2;
        var githubRepo = GetOption(args, "--github-pr");

        if (string.IsNullOrWhiteSpace(repo) || string.IsNullOrWhiteSpace(checkCmd)
            || string.IsNullOrWhiteSpace(allowedCsv) || string.IsNullOrWhiteSpace(failureDesc))
            return UsageError("run-meta 需要 --repo、--check、--allowed 与 --failure 参数。");

        var fullRepo = Path.GetFullPath(repo);
        var head = await RunGitHeadAsync(fullRepo, ct).ConfigureAwait(false);
        var allowed = allowedCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var cmdParts = SplitCommandLine(checkCmd);
        if (cmdParts.Count == 0) return UsageError("--check 命令不能为空。");

        var err = ChatClientFactory.TryResolve(null, out var catalog, out _);
        if (err is not null || catalog is null)
            return UsageError($"run-meta 需要有效的 provider 配置：{err ?? "未配置"}");

        using var http = OutboundHttp.Create(Log.Warning);
        var client = ChatClientFactory.Create(catalog.Selected, http);
        using var disposableClient = client as IDisposable;

        var metaRoot = Path.Combine(root, "meta");
        var ledger = new HarnessReflectionLedger(Path.Combine(root, "reflections"));
        var campaign = new MetaHarnessCampaign(
            metaRoot,
            client,
            u => new HarnessResourceUsage((u.InputTokenCount ?? 0) + (u.OutputTokenCount ?? 0), 0m, "USD"));

        var plan = new SdkPatchValidationPlan(
            fullRepo,
            head,
            allowed,
            [new("regression", cmdParts[0], cmdParts.Skip(1).ToArray(), BaselineExpectedExitCode: 1, CandidateExpectedExitCode: 0, TimeoutSeconds: 120)])
        { RequireObservedImprovement = true };

        var baseBranch = GetOption(args, "--base-branch") ?? "main";
        IMetaPatchDelivery delivery = string.IsNullOrWhiteSpace(githubRepo)
            ? new LocalMetaDraftDelivery(Path.Combine(metaRoot, "deliveries"))
            : new GitHubMetaDraftDelivery(fullRepo, githubRepo, baseBranch, head, head);

        var result = await campaign.RunTournamentAsync(
            clusterId,
            plan,
            new Dictionary<string, string> { ["regression"] = failureDesc },
            new HarnessTournamentOptions { CandidateCount = Math.Clamp(candidates, 1, 5) },
            ledger,
            delivery: delivery,
            ct: ct).ConfigureAwait(false);

        if (asJson)
            Output.Line(JsonSerializer.Serialize(result, IndentedJson));
        else
            Output.Line($"Meta 战役 {result.CampaignId}：{result.Stage} — {result.Reason}");
        return result.Stage is "Delivered" or "ReviewReady" ? 0 : 1;
    }

    private static async Task<int> RunDecisionAsync(string root, string[] args, bool approved, bool asJson, CancellationToken ct)
    {
        var proposalId = GetOption(args, "--proposal");
        var reason = GetOption(args, "--reason");
        if (string.IsNullOrWhiteSpace(proposalId))
            return UsageError("必须提供 --proposal <ID>。");
        if (!IsSafeIdentifier(proposalId))
            return UsageError("--proposal 标识无效（禁止路径穿越）。");
        if (string.IsNullOrWhiteSpace(reason))
            return UsageError("激活审批强制要求非空 --reason（fail-closed）。");

        var propDir = Path.GetFullPath(Path.Combine(root, "proposals"));
        var propPath = Path.GetFullPath(Path.Combine(propDir, proposalId + ".json"));
        if (!propPath.StartsWith(propDir + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return UsageError("--proposal 路径越界。");
        if (!File.Exists(propPath))
            return UsageError($"找不到提案：{propPath}");
        var decisionPath = Path.Combine(propDir, proposalId + ".decision.json");
        if (File.Exists(decisionPath))
            return UsageError($"提案 '{proposalId}' 已完成审批决策，禁止重复审批或覆盖。");

        var proposal = JsonSerializer.Deserialize<PendingActivationProposal>(await File.ReadAllBytesAsync(propPath, ct).ConfigureAwait(false), Json)
            ?? throw new InvalidDataException("提案文件损坏。");

        var store = new HarnessBundleStore(Path.Combine(root, "store"));
        HarnessHostActivationResult result;
        if (!approved)
        {
            var current = await store.GetActiveAsync(proposal.BundleName, ct).ConfigureAwait(false);
            result = new HarnessHostActivationResult(false, current, reason.Trim());
        }
        else
        {
            var gate = new HarnessHostActivationGate(store, (_, _) =>
                Task.FromResult(new HarnessActivationDecision(true, reason.Trim())));
            result = await gate.RequestActivationAsync(
                proposal.CampaignId,
                proposal.Candidate,
                proposal.Evaluation,
                proposal.Delivery,
                ct).ConfigureAwait(false);
        }

        await WriteAtomicJsonAsync(decisionPath, new
        {
            proposalId,
            approved,
            reason = reason.Trim(),
            result.Activated,
            activationRevision = result.Activation?.Revision,
            decidedAtUtc = DateTimeOffset.UtcNow
        }, ct).ConfigureAwait(false);

        if (asJson)
            Output.Line(JsonSerializer.Serialize(result, IndentedJson));
        else
            Output.Line(!approved
                ? $"已拒绝提案 '{proposalId}'（bundle '{proposal.BundleName}' 未激活，原因：{result.Reason}）。"
                : result.Activated
                    ? $"已批准并原子激活 bundle '{proposal.BundleName}' → 修订版 {result.Activation?.Revision}（原因：{result.Reason}）。"
                    : $"未激活 bundle '{proposal.BundleName}'（原因：{result.Reason}）。");
        return !approved || result.Activated ? 0 : 1;
    }

    private static async Task<int> RunRollbackAsync(string root, string[] args, bool asJson, CancellationToken ct)
    {
        var bundleName = GetOption(args, "--bundle");
        var reason = GetOption(args, "--reason");
        if (string.IsNullOrWhiteSpace(bundleName) || string.IsNullOrWhiteSpace(reason))
            return UsageError("rollback 需要 --bundle <NAME> 与非空 --reason <TEXT>。");

        var store = new HarnessBundleStore(Path.Combine(root, "store"));
        var active = await store.GetActiveAsync(bundleName, ct).ConfigureAwait(false);
        if (active is null)
            return UsageError($"bundle '{bundleName}' 当前没有活动版本。");

        var rolled = await store.RollbackAsync(bundleName, active.Revision, reason.Trim(), ct).ConfigureAwait(false);
        if (asJson)
            Output.Line(JsonSerializer.Serialize(rolled, IndentedJson));
        else
            Output.Line($"已回滚 bundle '{bundleName}'：{active.Revision} → {rolled.Revision}（当前哈希 {rolled.Version.ContentHash[..12]}）。");
        return 0;
    }

    private static async Task<HarnessClusterOutcome> StageClusterAsync(
        string intakeRoot, string lane, HarnessClusterWorkOrder order, CancellationToken ct)
    {
        var dir = Path.Combine(intakeRoot, "staged", lane);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, order.ClusterId + ".json");
        await WriteAtomicJsonAsync(path, new
        {
            clusterId = order.ClusterId,
            lane,
            route = order.Cluster.Route.ToString(),
            signal = HarnessEvidenceRedaction.Redact(order.Cluster.Signal),
            sessions = order.Cluster.Sessions,
            workItems = order.Cluster.WorkItemIds.Count,
            workItemIds = order.Cluster.WorkItemIds,
            extractedTasks = order.ExtractedTasks.Select(t => t with { Prompt = HarnessEvidenceRedaction.Redact(t.Prompt) }).ToArray(),
            failureSummaries = order.FailureSummaries.Select(HarnessEvidenceRedaction.Redact).ToArray(),
            activationGate = "host-approval-required",
            extensionContract = HarnessExtensionContracts.AgentPlugin
        }, ct).ConfigureAwait(false);
        return new HarnessClusterOutcome(
            order.ClusterId, order.Cluster.Route, order.Cluster.Signal,
            "StagedForReview",
            $"Sanitized {lane} work order staged via CLI; explicit approval required.",
            DeliveryLocation: path,
            Activated: false);
    }

    private static async Task WriteAtomicJsonAsync(string path, object payload, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, JsonSerializer.SerializeToUtf8Bytes(payload, IndentedJson), ct).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static async Task<IReadOnlyList<StoreRecord>> ReadJsonlSnapshotAsync(string path, CancellationToken ct)
    {
        var records = new List<StoreRecord>();
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;
                var hasSeq = root.TryGetProperty("Sequence", out var seqEl) || root.TryGetProperty("sequence", out seqEl);
                var hasKind = root.TryGetProperty("Kind", out var kindEl) || root.TryGetProperty("kind", out kindEl);
                var hasPayload = root.TryGetProperty("Payload", out var payloadEl) || root.TryGetProperty("payload", out payloadEl);
                if (!hasSeq || !hasKind || !hasPayload || seqEl.ValueKind != JsonValueKind.Number || kindEl.ValueKind != JsonValueKind.String)
                    continue;
                if (!seqEl.TryGetInt64(out var seq) || !Enum.TryParse<StoreRecordKind>(kindEl.GetString(), out var kind))
                    continue;
                records.Add(new StoreRecord(seq, kind, payloadEl.Clone()));
            }
            catch (JsonException) { break; }
        }
        return records;
    }

    private static async Task<string> RunGitHeadAsync(string repo, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = repo, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("rev-parse");
        psi.ArgumentList.Add("HEAD");
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start git.");
        var stdout = await proc.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
        var stderr = await proc.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        if (proc.ExitCode != 0) throw new InvalidOperationException($"git rev-parse HEAD failed: {stderr.Trim()}");
        return stdout.Trim();
    }

    private static List<string> SplitCommandLine(string command)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        var inQuote = false;
        foreach (var ch in command)
        {
            if (ch == '"') { inQuote = !inQuote; continue; }
            if (char.IsWhiteSpace(ch) && !inQuote)
            {
                if (current.Length > 0) { parts.Add(current.ToString()); current.Clear(); }
                continue;
            }
            current.Append(ch);
        }
        if (current.Length > 0) parts.Add(current.ToString());
        return parts;
    }

    private static string? GetOption(string[] args, string flag)
    {
        for (var i = 0; i < args.Length - 1; i++)
            if (args[i] == flag) return args[i + 1];
        return null;
    }

    private static bool IsSafeIdentifier(string value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && !value.Contains("..", StringComparison.Ordinal)
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    private static string ResolveConfinedDirectory(string rootDir, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
            throw new InvalidDataException("Artifact directory must be a relative path inside the candidate clone.");
        var fullRoot = Path.GetFullPath(rootDir);
        var fullTarget = Path.GetFullPath(Path.Combine(fullRoot, relativePath));
        if (!string.Equals(fullTarget, fullRoot, StringComparison.Ordinal)
            && !fullTarget.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidDataException("Artifact directory escapes the validated candidate clone.");
        for (var probe = fullTarget; probe.Length > fullRoot.Length; probe = Path.GetDirectoryName(probe)!)
        {
            if (Directory.Exists(probe) && new DirectoryInfo(probe).LinkTarget is not null)
                throw new InvalidDataException("Artifact directory must not traverse symlinks.");
        }
        return fullTarget;
    }

    private static int UsageError(string message)
    {
        Console.Error.WriteLine($"harness: {message}");
        PrintHelp();
        return 2;
    }

    private sealed class SnapshotAgentStore(string sessionId, IReadOnlyList<StoreRecord> records) : IAgentStore
    {
        public string SessionId => sessionId;
        public StoreDurability Durability => StoreDurability.SurvivesProcessCrash;
        public ValueTask CommitAsync(StoreRecord record, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Read-only diagnose snapshot.");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public async IAsyncEnumerable<StoreRecord> ReadCommittedAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var r in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return r;
            }
            await Task.CompletedTask;
        }
    }
}
