using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dougong.Agent;
using Dougong.Ai;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Experiment;

internal sealed record Trial(string Task, int Repeat, string Status, bool SkillLoaded, string Outcome,
    Check[] Checks, string FinalText, string SourceHash, double ElapsedSeconds, UsageRecord[] Usage, string Directory)
{
    public int PublicExampleCalls { get; init; }
    public int PublicExamplePasses { get; init; }
    public bool PublicExamplesPassedForFinalSource { get; init; }
}
internal sealed record RunReport(string Schema, string Arm, string Split, string Mode, int Repeats,
    string Model, string ProviderOrigin, string Protocol, string? ReasoningEffort, string HarnessHash,
    string SkillHash, string SkillFile, string SuiteHash, string? ParentSkillHash, DateTimeOffset StartedAt, Trial[] Trials)
{
    public string ThinkingMode { get; init; } = "provider-default";
    public string FeedbackMode { get; init; } = "build-only";
}
internal sealed record Candidate(string Schema, string ParentSkillHash, string SkillHash, string SkillFile,
    string BaselineReport, string Model, string[] SourceTasks);

internal static class Program
{
    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private const int MaxRounds = 8;
    private static string ThinkingMode => Environment.GetEnvironmentVariable("DOUGONG_EXPERIMENT_THINKING") ?? "provider-default";
    private static string FeedbackMode => Environment.GetEnvironmentVariable("DOUGONG_EXPERIMENT_FEEDBACK") ?? "build-only";
    private const string SystemPrompt = "You are fixing a small .NET program. Use only the provided tools. " +
        "Skills describe reusable methods; load an applicable skill when useful. Work within the task contract.";
    private static readonly string HarnessHash = Hash(SystemPrompt + Fixtures.Project + Fixtures.Seed +
        ":rounds=8:output=8192:calls=12:seconds=180:builds=2:" +
        Hash(File.ReadAllBytes(typeof(LoopAgentRuntime).Assembly.Location)) +
        Hash(File.ReadAllBytes(typeof(ChatClientFactory).Assembly.Location)) +
        Hash(File.ReadAllBytes(typeof(Program).Assembly.Location)));
    private static readonly string SuiteHash = Hash(JsonSerializer.Serialize(Fixtures.Scenarios));

    internal static async Task<int> Main(string[] args)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(args.Length > 0 && args[0] is "read-first-run" or "surface-run" or "transaction-run" or "directed-run" or "actions-run" or "guard-run" or "boundary-run" or "live-diversity-close" or "live-submission-close" or "live-diversity-resume" or "live-diversity-run" or "live-submission-resume" or "live-submission-run" or "truncation-collect-run" or "executable-harness-run" or "transfer-run" or "sdk-history-run" or "sdk-history-v2-run" or "real-harness-run" or "real-harness-v2-run" or "real-harness-v3-run" or "real-harness-v4-run" or "real-harness-v5-run" or "real-harness-v6-run" or "real-harness-v7-run" or "adaptive-harness-run" or "adaptive-harness-v9-run" or "adaptive-harness-v10-run" or "adaptive-harness-v11-run" or "adaptive-harness-v12-run" or "adaptive-harness-v13-run" or "adaptive-harness-v14-run" or "adaptive-harness-v15-run" or "adaptive-harness-v16-run" ? 65 : args.Length > 0 && args[0] is "next-run" or "workflow-run" or "structural-run" ? 40 : 25));
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        try
        {
            if (args.Length == 1 && args[0] is "read-first-check" or "read-first-run")
                return await HistoricalExperiment.RunBoundaryAsync(args[0] == "read-first-run", stop.Token, 8);
            if (args.Length == 1 && args[0] is "surface-check" or "surface-run")
                return await HistoricalExperiment.RunBoundaryAsync(args[0] == "surface-run", stop.Token, 7);
            if (args.Length == 1 && args[0] is "transaction-check" or "transaction-run")
                return await HistoricalExperiment.RunBoundaryAsync(args[0] == "transaction-run", stop.Token, 6);
            if (args.Length == 1 && args[0] is "directed-check" or "directed-run")
                return await HistoricalExperiment.RunBoundaryAsync(args[0] == "directed-run", stop.Token, 5);
            if (args.Length == 1 && args[0] is "actions-check" or "actions-run")
                return await HistoricalExperiment.RunBoundaryAsync(args[0] == "actions-run", stop.Token, 4);
            if (args.Length == 1 && args[0] is "guard-check" or "guard-run")
                return await HistoricalExperiment.RunBoundaryAsync(args[0] == "guard-run", stop.Token, 3);
            if (args.Length == 1 && args[0] is "boundary-check" or "boundary-run")
                return await HistoricalExperiment.RunBoundaryAsync(args[0] == "boundary-run", stop.Token);
            if (args.Length == 1 && args[0] is "live-submission-close" or "live-diversity-close") return await HistoricalExperiment.ResumeLiveSubmissionAsync(stop.Token, diverse: args[0] == "live-diversity-close", completeCollection: true);
            if (args.Length == 1 && args[0] == "live-diversity-resume") return await HistoricalExperiment.ResumeLiveSubmissionAsync(stop.Token, diverse: true);
            if (args.Length == 1 && args[0] is "live-diversity-check" or "live-diversity-run") return await HistoricalExperiment.RunLiveSubmissionAsync(args[0] == "live-diversity-run", stop.Token, diverse: true);
            if (args.Length == 1 && args[0] == "live-submission-resume") return await HistoricalExperiment.ResumeLiveSubmissionAsync(stop.Token);
            if (args.Length == 1 && args[0] is "live-submission-check" or "live-submission-run") return await HistoricalExperiment.RunLiveSubmissionAsync(args[0] == "live-submission-run", stop.Token);
            if (args.Length == 1 && args[0] == "truncation-collect-run") return await HistoricalExperiment.CollectTruncationSamplesAsync(stop.Token);
            if (args.Length == 1 && args[0] == "executable-recovery-proof-v2-run") return await HistoricalExperiment.RunExecutableRecoveryProofAsync(stop.Token, 2);
            if (args.Length == 1 && args[0] == "executable-recovery-proof-run") return await HistoricalExperiment.RunExecutableRecoveryProofAsync(stop.Token);
            if (args.Length == 1 && args[0] == "executable-harness-check") return await HistoricalExperiment.RunExecutableCampaignAsync(false, stop.Token);
            if (args.Length == 1 && args[0] == "executable-harness-run") return await HistoricalExperiment.RunExecutableCampaignAsync(true, stop.Token);
            if (args.Length == 1 && args[0] == "proposal-pro-codec-run") return await HistoricalExperiment.RunProposalCodecAsync(stop.Token, proTeacher: true);
            if (args.Length == 1 && args[0] == "adaptive-harness-v16-run") return await HistoricalExperiment.RunAdaptiveHarnessAsync(true, stop.Token, revision: 16);
            if (args.Length == 1 && args[0] == "adaptive-harness-v16-check") return await HistoricalExperiment.RunAdaptiveHarnessAsync(false, stop.Token, revision: 16);
            if (args.Length == 1 && args[0] == "proposal-codec-run") return await HistoricalExperiment.RunProposalCodecAsync(stop.Token);
            if (args.Length == 1 && args[0] == "adaptive-harness-v15-run") return await HistoricalExperiment.RunAdaptiveHarnessAsync(true, stop.Token, revision: 15);
            if (args.Length == 1 && args[0] == "adaptive-harness-v15-check") return await HistoricalExperiment.RunAdaptiveHarnessAsync(false, stop.Token, revision: 15);
            if (args.Length == 1 && args[0] == "adaptive-harness-v14-run") return await HistoricalExperiment.RunAdaptiveHarnessAsync(true, stop.Token, revision: 14);
            if (args.Length == 1 && args[0] == "adaptive-harness-v14-check") return await HistoricalExperiment.RunAdaptiveHarnessAsync(false, stop.Token, revision: 14);
            if (args.Length == 1 && args[0] == "adaptive-harness-v13-run") return await HistoricalExperiment.RunAdaptiveHarnessAsync(true, stop.Token, revision: 13);
            if (args.Length == 1 && args[0] == "adaptive-harness-v13-check") return await HistoricalExperiment.RunAdaptiveHarnessAsync(false, stop.Token, revision: 13);
            if (args.Length == 1 && args[0] == "adaptive-harness-v12-run") return await HistoricalExperiment.RunAdaptiveHarnessAsync(true, stop.Token, revision: 12);
            if (args.Length == 1 && args[0] == "adaptive-harness-v12-check") return await HistoricalExperiment.RunAdaptiveHarnessAsync(false, stop.Token, revision: 12);
            if (args.Length == 1 && args[0] == "adaptive-harness-v11-run") return await HistoricalExperiment.RunAdaptiveHarnessAsync(true, stop.Token, revision: 11);
            if (args.Length == 1 && args[0] == "adaptive-harness-v11-check") return await HistoricalExperiment.RunAdaptiveHarnessAsync(false, stop.Token, revision: 11);
            if (args.Length == 1 && args[0] == "adaptive-harness-v10-run") return await HistoricalExperiment.RunAdaptiveHarnessAsync(true, stop.Token, revision: 10);
            if (args.Length == 1 && args[0] == "adaptive-harness-v10-check") return await HistoricalExperiment.RunAdaptiveHarnessAsync(false, stop.Token, revision: 10);
            if (args.Length == 1 && args[0] == "adaptive-harness-v9-run") return await HistoricalExperiment.RunAdaptiveHarnessAsync(true, stop.Token, revision: 9);
            if (args.Length == 1 && args[0] == "adaptive-harness-v9-check") return await HistoricalExperiment.RunAdaptiveHarnessAsync(false, stop.Token, revision: 9);
            if (args.Length == 1 && args[0] == "adaptive-harness-run") return await HistoricalExperiment.RunAdaptiveHarnessAsync(true, stop.Token);
            if (args.Length == 1 && args[0] == "adaptive-harness-check") return await HistoricalExperiment.RunAdaptiveHarnessAsync(false, stop.Token);
            if (args.Length == 1 && args[0] == "real-harness-v7-check")
                return await HistoricalExperiment.RunRealHarnessAsync(false, stop.Token, reliableHandoff: true);
            if (args.Length == 1 && args[0] == "real-harness-v7-run")
                return await HistoricalExperiment.RunRealHarnessAsync(true, stop.Token, reliableHandoff: true);
            if (args.Length == 1 && args[0] == "real-harness-v6-check")
                return await HistoricalExperiment.RunRealHarnessAsync(false, stop.Token, splitEvidence: true);
            if (args.Length == 1 && args[0] == "real-harness-v6-run")
                return await HistoricalExperiment.RunRealHarnessAsync(true, stop.Token, splitEvidence: true);
            if (args.Length == 1 && args[0] == "real-harness-v5-check")
                return await HistoricalExperiment.RunRealHarnessAsync(false, stop.Token, compactReview: true);
            if (args.Length == 1 && args[0] == "real-harness-v5-run")
                return await HistoricalExperiment.RunRealHarnessAsync(true, stop.Token, compactReview: true);
            if (args.Length == 1 && args[0] == "real-harness-v4-check")
                return await HistoricalExperiment.RunRealHarnessAsync(false, stop.Token, contractAudit: true);
            if (args.Length == 1 && args[0] == "real-harness-v4-run")
                return await HistoricalExperiment.RunRealHarnessAsync(true, stop.Token, contractAudit: true);
            if (args.Length == 1 && args[0] == "real-harness-v3-check")
                return await HistoricalExperiment.RunRealHarnessAsync(false, stop.Token, structural: true);
            if (args.Length == 1 && args[0] == "real-harness-v3-run")
                return await HistoricalExperiment.RunRealHarnessAsync(true, stop.Token, structural: true);
            if (args.Length == 1 && args[0] == "real-harness-v2-check")
                return await HistoricalExperiment.RunRealHarnessAsync(false, stop.Token, secondBatch: true);
            if (args.Length == 1 && args[0] == "real-harness-v2-run")
                return await HistoricalExperiment.RunRealHarnessAsync(true, stop.Token, secondBatch: true);
            if (args.Length == 1 && args[0] == "real-harness-check")
                return await HistoricalExperiment.RunRealHarnessAsync(false, stop.Token);
            if (args.Length == 1 && args[0] == "real-harness-run")
                return await HistoricalExperiment.RunRealHarnessAsync(true, stop.Token);
            if (args.Length == 1 && args[0] == "sdk-history-v2-check")
                return await HistoricalExperiment.RunSdkHistoryAsync(false, stop.Token, reliable: true);
            if (args.Length == 1 && args[0] == "sdk-history-v2-run")
                return await HistoricalExperiment.RunSdkHistoryAsync(true, stop.Token, reliable: true);
            if (args.Length == 1 && args[0] == "sdk-history-check")
                return await HistoricalExperiment.RunSdkHistoryAsync(false, stop.Token);
            if (args.Length == 1 && args[0] == "sdk-history-run")
                return await HistoricalExperiment.RunSdkHistoryAsync(true, stop.Token);
            if (args.Length == 1 && args[0] == "transfer-selection-check")
                return await HistoricalExperiment.CheckTransferSelectionAsync(stop.Token);
            if (args.Length == 2 && args[0] == "transfer-run")
                return await HistoricalExperiment.RunTransferAsync(args[1], stop.Token);
            if (args.Length == 1 && args[0] == "final-request-check")
                return await HistoricalExperiment.CheckFinalRequestAsync(stop.Token);
            if (args.Length == 2 && args[0] == "final-request-run")
                return await HistoricalExperiment.RunWorkflowAblationAsync(args[1], stop.Token, finalOnly: true);
            if (args.Length == 1 && args[0] == "diagnostic-context-check")
                return await HistoricalExperiment.CheckDiagnosticContextAsync(stop.Token);
            if (args.Length == 2 && args[0] == "diagnostic-context-run")
                return await HistoricalExperiment.RunWorkflowAblationAsync(args[1], stop.Token, diagnostic: true);
            if (args.Length == 1 && args[0] == "gate-feedback-check")
                return await HistoricalExperiment.CheckGateFeedbackAsync(stop.Token);
            if (args.Length == 2 && args[0] == "gate-feedback-run")
                return await HistoricalExperiment.RunWorkflowAblationAsync(args[1], stop.Token, feedback: true);
            if (args.Length == 1 && args[0] == "gate-v3-check")
                return await HistoricalExperiment.RunCorpusAsync(false, 1, stop.Token, gateV3: true);
            if (args.Length == 2 && args[0] == "gate-v3-run")
                return await HistoricalExperiment.RunCorpusAsync(true, 2, stop.Token, split: args[1], gateV3: true);
            if (args.Length == 1 && args[0] == "structural-check")
                return await HistoricalExperiment.CheckPrecommitCompilationAsync(stop.Token);
            if (args.Length == 2 && args[0] == "structural-run")
                return await HistoricalExperiment.RunWorkflowAblationAsync(args[1], stop.Token, structural: true);
            if (args.Length == 1 && args[0] == "workflow-check")
                return await HistoricalExperiment.CheckWorkflowAblationAsync(stop.Token);
            if (args.Length == 2 && args[0] == "workflow-run")
                return await HistoricalExperiment.RunWorkflowAblationAsync(args[1], stop.Token);
            if (args.Length == 1 && args[0] == "next-selection-check")
                return await HistoricalExperiment.CheckExpandedSelectionAsync(stop.Token);
            if (args.Length == 1 && args[0] == "next-check")
                return await HistoricalExperiment.RunCorpusAsync(false, 1, stop.Token, expanded: true);
            if (args.Length == 2 && args[0] == "next-run")
                return await HistoricalExperiment.RunCorpusAsync(true, 2, stop.Token, split: args[1], expanded: true);
            if (args.Length == 1 && args[0] is "history-check" or "history-run")
                return await HistoricalExperiment.RunAsync(args[0] == "history-run", stop.Token);
            if (args.Length == 1 && args[0] == "corpus-pair-check")
                return await HistoricalExperiment.CheckCorpusPairAsync(stop.Token);
            if (args.Length == 3 && args[0] == "corpus-propose")
                return await HistoricalExperiment.ProposeCorpusAsync(args[1..], stop.Token);
            if (args.Length == 3 && args[0] == "corpus-paired")
            {
                return await HistoricalExperiment.RunCorpusAsync(true, 2, stop.Token, args[2], args[1]);
            }
            if (args.Length == 2 && args[0] == "corpus-check" && args[1] == "validation")
                return await HistoricalExperiment.RunCorpusAsync(false, 1, stop.Token, split: "validation");
            if (args.Length == 1 && args[0] == "corpus-check")
                return await HistoricalExperiment.RunCorpusAsync(false, 1, stop.Token);
            if (args.Length is 2 or 3 && args[0] == "corpus-run")
            {
                if (args[1] != "development") throw new ArgumentException("corpus-run currently permits development only; validation and final-holdout remain reserved.");
                var repeats = args.Length == 3 && int.TryParse(args[2], out var count) ? count : args.Length == 2 ? 2 : 0;
                if (repeats is < 1 or > 3) throw new ArgumentException("corpus-run repeats must be 1..3.");
                return await HistoricalExperiment.RunCorpusAsync(true, repeats, stop.Token);
            }
            if (args.Length == 1 && args[0] == "self-check") return await SelfCheckAsync(stop.Token);
            if (args.Length == 2 && args[0] == "propose") return await ProposeAsync(args[1], stop.Token);
            if (args.Length == 3 && args[0] == "compare") return Compare(args[1], args[2]);
            if (args.Length is >= 4 and <= 5 && args[0] == "run")
                return await RunAsync(args[1], args[2], args[3], args.Length == 5 ? int.Parse(args[4]) : 1, stop.Token);
            Console.WriteLine("Commands:\n  self-check\n  history-check\n  history-run\n  corpus-check\n  corpus-run development [repeats:1..3, default 2]\n  run baseline|<candidate.json> discovery|diagnostic development|validation|holdout [repeats:1..3]\n  propose <development-baseline-report.json>\n  compare <baseline-report.json> <candidate-report.json>");
            return 2;
        }
        catch (OperationCanceledException) { Console.WriteLine("STOPPED: cancelled or experiment time budget exhausted; no automatic replay."); return 2; }
        catch (Exception ex)
        {
            // Provider exceptions can include remote response content. Do not print unfiltered bodies.
            Console.Error.WriteLine($"FAILED: {ex.GetType().Name}. No activation was performed.");
            if (ex is ArgumentException or InvalidDataException) Console.Error.WriteLine(ex.Message);
            return 2;
        }
    }

    private static ChatProviderConfig? ResolveProvider()
    {
        var error = ChatClientFactory.TryResolve(null, out var catalog, out _);
        if (error is not null || catalog is null || string.IsNullOrWhiteSpace(catalog.Selected.Model))
        {
            Console.WriteLine("NOT RUN: configure DOUGONG_PROVIDER_BASE / MODEL / KEY, or an existing Dougong config.toml and credentials.");
            return null;
        }
        if (ThinkingMode is not ("provider-default" or "disabled")) throw new ArgumentException("DOUGONG_EXPERIMENT_THINKING must be provider-default or disabled.");
        if (ThinkingMode == "disabled" && (catalog.Selected.Protocol != ChatProtocol.AnthropicMessages || catalog.Selected.ReasoningEffort is not null))
            throw new ArgumentException("The disabled profile requires Anthropic Messages and no conflicting reasoning_effort.");
        if (FeedbackMode is not ("build-only" or "public-examples")) throw new ArgumentException("DOUGONG_EXPERIMENT_FEEDBACK must be build-only or public-examples.");
        return catalog.Selected;
    }

    private static string NewDirectory(string label)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Dougong.slnx"))) root = root.Parent;
        if (root is null) throw new IOException("Run this experiment from the Dougong checkout.");
        var path = Path.Combine(root.FullName, "artifacts", "evolution", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") +
            "-" + label + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(path);
        return path;
    }

    private static async Task<int> RunAsync(string arm, string mode, string split, int repeats, CancellationToken ct)
    {
        if (mode is not ("discovery" or "diagnostic") || split is not ("development" or "validation" or "holdout") || repeats is < 1 or > 3)
            throw new ArgumentException("Invalid mode, split or repeat count.");
        var config = ResolveProvider();
        if (config is null) return 2;
        Candidate? candidate = arm == "baseline" ? null : Read<Candidate>(arm);
        if (candidate is not null && candidate.Schema != "evolution-candidate.v1") throw new InvalidDataException("Unknown candidate schema.");
        var skillText = candidate is null ? Fixtures.BaselineSkill : File.ReadAllText(candidate.SkillFile);
        ValidateSkill(skillText);
        if (candidate is not null && Hash(skillText) != candidate.SkillHash) throw new InvalidDataException("Candidate content changed.");
        if (candidate is not null && candidate.ParentSkillHash != Hash(Fixtures.BaselineSkill)) throw new InvalidDataException("Candidate parent mismatch.");
        var started = DateTimeOffset.UtcNow;
        var dir = NewDirectory(candidate is null ? "baseline" : "candidate");
        var skills = Path.Combine(dir, "skills");
        var skillFile = Path.Combine(skills, Fixtures.SkillName, "SKILL.md");
        Directory.CreateDirectory(Path.GetDirectoryName(skillFile)!);
        await File.WriteAllTextAsync(skillFile, skillText, new UTF8Encoding(false), ct);
        var reportFile = Path.Combine(dir, "report.json");
        var trials = new List<Trial>();
        var report = new RunReport("evolution-run.v1", candidate is null ? "baseline" : "candidate", split, mode, repeats,
            config.Model, new Uri(config.BaseUrl).GetLeftPart(UriPartial.Path), config.Protocol.ToString(), config.ReasoningEffort,
            Hash(HarnessHash + JsonSerializer.Serialize(new { config.Compat, config.MessagesPath, ThinkingMode, FeedbackMode })),
            Hash(skillText), skillFile, SuiteHash, candidate?.ParentSkillHash, started, []) { ThinkingMode = ThinkingMode, FeedbackMode = FeedbackMode };
        // Write a manifest before any requests and a checkpoint after each completed trial.
        await WriteAsync(reportFile, report, ct);
        Console.WriteLine($"RUN: {report.Arm} {mode} {split}; model={config.Model}; report={reportFile}");
        foreach (var scenario in Fixtures.Scenarios.Where(s => s.Split == split))
        for (var repeat = 1; repeat <= repeats; repeat++)
        {
            ct.ThrowIfCancellationRequested();
            Console.WriteLine($"START {scenario.Id} repeat={repeat}");
            var trialDir = Path.Combine(dir, scenario.Id + "-" + repeat);
            Directory.CreateDirectory(trialDir);
            var trial = await TrialAsync(config, scenario, repeat, mode, skills, trialDir, ct);
            if (Hash(await File.ReadAllTextAsync(skillFile, ct)) != report.SkillHash)
                trial = trial with { Status = "infrastructure-failed", Checks = [new("snapshot", false, "skill-content-changed")] };
            trials.Add(trial);
            report = report with { Trials = trials.ToArray() };
            await WriteAsync(reportFile, report, CancellationToken.None);
            Console.WriteLine($"RESULT {scenario.Id}: {trial.Status}; loaded={trial.SkillLoaded}; {trial.Checks.Count(c => c.Passed)}/{trial.Checks.Length}");
            if (trial.Status == "infrastructure-failed")
            {
                Console.WriteLine("STOPPED: infrastructure failure; inspect local evidence, do not count it as a skill failure.");
                return 2;
            }
        }
        return trials.All(t => t.Status == "passed") ? 0 : 1;
    }

    private static async Task<Trial> TrialAsync(ChatProviderConfig config, Scenario scenario, int repeat,
        string mode, string skills, string dir, CancellationToken ct)
    {
        var workspace = Path.Combine(dir, "workspace");
        await Execution.PrepareAsync(workspace, Fixtures.Seed, ct);
        var ledger = new UsageLedger();
        var id = Guid.NewGuid().ToString("N");
        using var timed = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timed.CancelAfter(TimeSpan.FromSeconds(180));
        await using var store = await JsonlAgentStore.OpenAsync(Path.Combine(dir, "session.jsonl"), id, ct);
        var dispatcher = new ToolDispatcher(new ExperimentApprover(), sessionId: id, turnId: "repair", workspace: workspace, store: store);
        foreach (var tool in new[] { "read_file", "write_program", "build" }) dispatcher.Register(new ExperimentTool(tool, workspace));
        var publicExamples = FeedbackMode == "public-examples" ? new PublicExamplesTool(workspace) : null;
        if (publicExamples is not null) dispatcher.Register(publicExamples);
        var discovery = new SkillDiscovery([new SkillRoot(100, "experiment", skills)]);
        dispatcher.Register(new SkillTool(discovery));
        using var http = new HttpClient(new TransportTraceHandler(dir, new SocketsHttpHandler(), ThinkingMode)) { Timeout = TimeSpan.FromMinutes(5) };
        using var recording = new RecordingClient(new UsageRecordingChatClient(ChatClientFactory.Create(config, http), ledger,
            id, config.Name, config.Model, config.Protocol), dir);
        var runtime = new LoopAgentRuntime(recording, dispatcher, new FixedStoreAccessor(store))
        {
            SystemPrompt = SystemPrompt, Skills = discovery, ReasoningEffort = config.ReasoningEffort,
        };
        var events = new List<AgentEvent>();
        var input = Fixtures.Contract + "\nTask focus: " + scenario.Focus +
            (publicExamples is not null ? "\n" + PublicExamplesTool.Instruction : "") +
            (mode == "diagnostic" ? $"\nBefore editing, load the {Fixtures.SkillName} skill using the skill tool." : "");
        var clock = Stopwatch.StartNew();
        var infrastructureFailure = false;
        try
        {
            await foreach (var evt in runtime.RunAsync(new AgentRunRequest(id, "repair", [], input, MaxRounds), timed.Token))
            {
                events.Add(evt);
                await File.AppendAllTextAsync(Path.Combine(dir, "events.jsonl"),
                    JsonSerializer.Serialize(evt, evt.GetType()) + "\n", CancellationToken.None);
                if (evt is not (AgentEvent.TextDelta or AgentEvent.ReasoningDelta or AgentEvent.ContextUsageReported))
                    RecordingClient.Timeline(dir, evt.GetType().Name, evt switch
                    {
                        AgentEvent.ToolCallRequested tool => tool.ToolId,
                        AgentEvent.ToolCallCompleted tool => tool.Result.ToolId + ":" + tool.Result.Outcome,
                        AgentEvent.RunFinished end => end.Outcome.ToString(),
                        _ => null,
                    });
            }
        }
        catch (OperationCanceledException) { infrastructureFailure = true; }
        catch (Exception) { infrastructureFailure = true; }
        var outcome = events.OfType<AgentEvent.RunFinished>().LastOrDefault()?.Outcome.ToString() ?? "no-terminal-event";
        if (outcome != AgentRunOutcome.Completed.ToString()) infrastructureFailure = true;
        var loaded = events.OfType<AgentEvent.ToolCallCompleted>().Any(e => IsSkillLoad(e.Result));
        var final = string.Concat(events.OfType<AgentEvent.TextDelta>().Select(e => e.Text));
        Check[] checks;
        if (infrastructureFailure) checks = [new("runtime", false, "provider-runtime-or-budget-incomplete")];
        else
        {
            var build = await Execution.BuildAsync(workspace, ct);
            await File.WriteAllTextAsync(Path.Combine(dir, "host-build.txt"), build.Output, ct);
            checks = build.ExitCode == 0 ? await Execution.VerifyAsync(workspace, scenario.Probes, ct)
                : [new("host-build", false, "build-failed")];
        }
        var status = infrastructureFailure ? "infrastructure-failed" : checks.All(c => c.Passed) ? "passed" : "task-failed";
        if (mode == "diagnostic" && !loaded && !infrastructureFailure)
        {
            status = "infrastructure-failed";
            checks = [.. checks, new("diagnostic-skill", false, "required-skill-not-loaded")];
        }
        var finalHash = Hash(await File.ReadAllTextAsync(Path.Combine(workspace, "Program.cs"), ct));
        return new(scenario.Id, repeat, status, loaded, outcome, checks, final, finalHash, clock.Elapsed.TotalSeconds,
            ledger.Records.ToArray(), dir)
        {
            PublicExampleCalls = publicExamples?.Calls ?? 0,
            PublicExamplePasses = publicExamples?.SuccessfulRuns ?? 0,
            PublicExamplesPassedForFinalSource = publicExamples?.LastVerifiedSourceHash == finalHash,
        };
    }

    private static async Task<int> ProposeAsync(string path, CancellationToken ct)
    {
        var baseline = Read<RunReport>(path);
        ValidateReport(baseline);
        if (baseline.Arm != "baseline" || baseline.Split != "development" || baseline.SkillHash != Hash(Fixtures.BaselineSkill))
            throw new InvalidDataException("Proposal requires a development baseline of the fixed original skill.");
        if (!baseline.Trials.Any(t => t.Status == "task-failed" && t.SkillLoaded))
        {
            Console.WriteLine("NO CANDIDATE: no observed task failure with the baseline skill loaded. Investigate task difficulty or skill selection first.");
            return 2;
        }
        var config = ResolveProvider();
        if (config is null) return 2;
        if (config.Model != baseline.Model) throw new InvalidDataException("Use the same model for this first experiment.");
        var dir = NewDirectory("proposal");
        var ledger = new UsageLedger();
        using var http = new HttpClient(new TransportTraceHandler(dir, new SocketsHttpHandler(), ThinkingMode)) { Timeout = TimeSpan.FromMinutes(5) };
        using var client = new RecordingClient(new UsageRecordingChatClient(ChatClientFactory.Create(config, http), ledger,
            "proposal", config.Name, config.Model, config.Protocol), dir);
        var evidence = baseline.Trials.Select(t => new
        {
            t.Task, t.Status, t.SkillLoaded, t.Checks, t.FinalText,
            Source = File.ReadAllText(Path.Combine(t.Directory, "workspace", "Program.cs")),
        });
        var prompt = "Improve this reusable skill based ONLY on the supplied development evidence. " +
            "Return a complete SKILL.md, keeping name repair-csv and an appropriate description in YAML frontmatter. " +
            "Do not embed task answers, source implementations, test data, change permissions, or claim tests were run. " +
            "Keep it under 8192 UTF-8 bytes. You cannot modify the task contract or evaluator.\n" +
            Fixtures.Contract + "\nBASELINE SKILL:\n" + Fixtures.BaselineSkill + "\nDEVELOPMENT EVIDENCE:\n" +
            JsonSerializer.Serialize(evidence);
        var response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, prompt)], cancellationToken: ct);
        var text = response.Text.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstLine = text.IndexOf('\n');
            if (firstLine >= 0 && text.EndsWith("```", StringComparison.Ordinal)) text = text[(firstLine + 1)..^3].Trim();
        }
        ValidateSkill(text);
        var skill = Path.Combine(dir, "SKILL.md");
        await File.WriteAllTextAsync(skill, text, new UTF8Encoding(false), ct);
        await WriteAsync(Path.Combine(dir, "candidate.json"), new Candidate("evolution-candidate.v1", baseline.SkillHash,
            Hash(text), skill, Path.GetFullPath(path), config.Model, baseline.Trials.Select(t => t.Task).Distinct().ToArray()), ct);
        await WriteAsync(Path.Combine(dir, "usage.json"), ledger.Records, ct);
        Console.WriteLine("CANDIDATE: " + Path.Combine(dir, "candidate.json") + " (not activated)");
        return 0;
    }

    private static int Compare(string baselinePath, string candidatePath)
    {
        var baseline = Read<RunReport>(baselinePath);
        var candidate = Read<RunReport>(candidatePath);
        ValidateReport(baseline); ValidateReport(candidate);
        if (baseline.Arm != "baseline" || candidate.Arm != "candidate" || candidate.ParentSkillHash != baseline.SkillHash ||
            baseline.Split != candidate.Split || baseline.Mode != candidate.Mode || baseline.Model != candidate.Model ||
            baseline.ProviderOrigin != candidate.ProviderOrigin || baseline.Protocol != candidate.Protocol ||
            baseline.ThinkingMode != candidate.ThinkingMode ||
            baseline.FeedbackMode != candidate.FeedbackMode ||
            baseline.ReasoningEffort != candidate.ReasoningEffort || baseline.HarnessHash != candidate.HarnessHash ||
            baseline.SuiteHash != candidate.SuiteHash || baseline.Repeats != candidate.Repeats)
            throw new InvalidDataException("Reports are not comparable: arm, parent, split, mode, model or harness differs.");
        var pairs = baseline.Trials.Join(candidate.Trials, t => (t.Task, t.Repeat), t => (t.Task, t.Repeat), (a, b) => (a, b)).ToArray();
        var summary = new
        {
            Baseline = Path.GetFullPath(baselinePath), Candidate = Path.GetFullPath(candidatePath),
            baseline.Split, baseline.Mode, baseline.FeedbackMode, Trials = pairs.Length,
            BaselinePassed = pairs.Count(p => p.a.Status == "passed"), CandidatePassed = pairs.Count(p => p.b.Status == "passed"),
            Improvements = pairs.Count(p => p.a.Status == "task-failed" && p.b.Status == "passed"),
            Regressions = pairs.Count(p => p.a.Status == "passed" && p.b.Status == "task-failed"),
            BaselineSkillLoads = baseline.Trials.Count(t => t.SkillLoaded), CandidateSkillLoads = candidate.Trials.Count(t => t.SkillLoaded),
            BaselinePublicExampleCalls = baseline.Trials.Sum(t => t.PublicExampleCalls),
            CandidatePublicExampleCalls = candidate.Trials.Sum(t => t.PublicExampleCalls),
            BaselineFinalSourcePublicPasses = baseline.Trials.Count(t => t.PublicExamplesPassedForFinalSource),
            CandidateFinalSourcePublicPasses = candidate.Trials.Count(t => t.PublicExamplesPassedForFinalSource),
            BaselineCalls = baseline.Trials.Sum(t => t.Usage.Length), CandidateCalls = candidate.Trials.Sum(t => t.Usage.Length),
            BaselineUnreportedCalls = baseline.Trials.Sum(t => t.Usage.Count(u => !u.Reported)),
            CandidateUnreportedCalls = candidate.Trials.Sum(t => t.Usage.Count(u => !u.Reported)),
            BaselineReportedTokens = baseline.Trials.SelectMany(t => t.Usage).Sum(u => u.EffectiveTotal ?? 0),
            CandidateReportedTokens = candidate.Trials.SelectMany(t => t.Usage).Sum(u => u.EffectiveTotal ?? 0),
            BaselineSeconds = baseline.Trials.Sum(t => t.ElapsedSeconds), CandidateSeconds = candidate.Trials.Sum(t => t.ElapsedSeconds),
            Decision = "evidence-only: development with public feedback is training performance; no automatic promotion or statistical improvement claim",
        };
        Console.WriteLine(JsonSerializer.Serialize(summary, Json));
        return 0;
    }

    private static void ValidateReport(RunReport report)
    {
        var expected = Fixtures.Scenarios.Where(s => s.Split == report.Split).SelectMany(s =>
            Enumerable.Range(1, report.Repeats).Select(r => (s.Id, r))).ToHashSet();
        if (report.Schema != "evolution-run.v1" || report.Repeats is < 1 or > 3 || expected.Count == 0 ||
            report.Trials.Length != expected.Count || !expected.SetEquals(report.Trials.Select(t => (t.Task, t.Repeat))) ||
            report.Trials.Any(t => t.Status is not ("passed" or "task-failed")))
            throw new InvalidDataException("Report incomplete, duplicated, unknown or affected by infrastructure failure.");
    }

    private static void ValidateSkill(string text)
    {
        var (metadata, content) = SkillFrontmatter.Split(text);
        if (metadata.Name != Fixtures.SkillName || !metadata.ModelInvocable || string.IsNullOrWhiteSpace(metadata.Description) ||
            string.IsNullOrWhiteSpace(content) || Encoding.UTF8.GetByteCount(text) > 8192)
            throw new InvalidDataException("Invalid skill name, description, body or size.");
    }

    internal static bool IsSkillLoad(ToolDispatchResult result, string? skillName = null) => result.ToolId == SkillTool.ToolId &&
        result.Outcome == ToolCallOutcome.Succeeded && result.Result is { } tool &&
        tool.Content.ValueKind == JsonValueKind.Object && tool.Content.TryGetProperty("ok", out var ok) &&
        ok.ValueKind == JsonValueKind.True && tool.Content.TryGetProperty("name", out var name) &&
        name.GetString() == (skillName ?? Fixtures.SkillName) && tool.Content.TryGetProperty("content", out var content) &&
        content.ValueKind == JsonValueKind.String && content.GetString()!.Contains("<skill_content", StringComparison.Ordinal);

    private static async Task<int> SelfCheckAsync(CancellationToken ct)
    {
        var dir = NewDirectory("self-check");
        var checks = new List<Check>();
        var good = Path.Combine(dir, "correct", "workspace");
        await Execution.PrepareAsync(good, Fixtures.Correct, ct);
        var build = await Execution.BuildAsync(good, ct);
        checks.Add(new("known-good-build", build.ExitCode == 0, build.Output));
        if (build.ExitCode == 0) checks.AddRange(await Execution.VerifyAsync(good, Fixtures.Scenarios.SelectMany(s => s.Probes), ct));
        var bad = Path.Combine(dir, "seed", "workspace");
        await Execution.PrepareAsync(bad, Fixtures.Seed, ct);
        var badBuild = await Execution.BuildAsync(bad, ct);
        var badChecks = badBuild.ExitCode == 0 ? await Execution.VerifyAsync(bad, Fixtures.Scenarios.SelectMany(s => s.Probes), ct) : [];
        checks.Add(new("defective-program-builds-but-fails", badBuild.ExitCode == 0 && badChecks.Any(c => !c.Passed), "seed must be executable and rejected"));
        var expected = new[] { new Row("a", "x", 1.01m), new Row("b", "y", 2m) };
        foreach (var (name, output) in new (string, string?)[]
        {
            ("missing", null), ("invalid", "done"), ("empty", "[]"),
            ("partial", "[{\"id\":\"a\",\"description\":\"x\",\"total\":1.01}]"),
            ("wrong-rounding", "[{\"id\":\"a\",\"description\":\"x\",\"total\":1.00},{\"id\":\"b\",\"description\":\"y\",\"total\":2}]"),
            ("string-number", "[{\"id\":\"a\",\"description\":\"x\",\"total\":\"1.01\"},{\"id\":\"b\",\"description\":\"y\",\"total\":2}]"),
        }) checks.Add(new("reject-" + name, !Fixtures.Judge(name, output, expected).Passed, "negative control"));
        ValidateSkill(Fixtures.BaselineSkill);
        var escaped = new ExperimentTool("read_file", good);
        var result = await escaped.ExecuteAsync(new("escape", "read_file", JsonSerializer.SerializeToElement(new { path = "../Program.cs" })), ct);
        checks.Add(new("read-tool-rejects-other-paths", result.Content.TryGetProperty("error", out _), "tool boundary, not an OS sandbox"));
        var skillRoot = Path.Combine(dir, "skills", Fixtures.SkillName);
        Directory.CreateDirectory(skillRoot);
        await File.WriteAllTextAsync(Path.Combine(skillRoot, "SKILL.md"), Fixtures.BaselineSkill, ct);
        var skillTool = new SkillTool(new SkillDiscovery([new SkillRoot(100, "self-check", Path.GetDirectoryName(skillRoot)!)]));
        var skillResult = await skillTool.ExecuteAsync(new("load", SkillTool.ToolId,
            JsonSerializer.SerializeToElement(new { name = Fixtures.SkillName })), ct);
        checks.Add(new("recognizes-real-skill-load-with-json-escaping", IsSkillLoad(new("load", SkillTool.ToolId,
            ToolCallOutcome.Succeeded, skillResult)), "inspect decoded content, not escaped JSON text"));
        checks.Add(new("rejects-skill-error-as-load", !IsSkillLoad(new("bad", SkillTool.ToolId, ToolCallOutcome.Succeeded,
            new(JsonSerializer.SerializeToElement(new { ok = false, name = Fixtures.SkillName, content = "<skill_content" })))), "semantic error is not a load"));
        checks.AddRange(await TransportChecks.RunAsync(dir, ct));
        checks.AddRange(HistoricalExperiment.CheckLiveSubmissionHost(dir));
        checks.AddRange(await ArgumentDecodeChecks.RunAsync(dir, ct));
        checks.AddRange(await PublicExamplesChecks.RunAsync(dir, ct));
        foreach (var check in checks) Console.WriteLine($"{(check.Passed ? "PASS" : "FAIL")} {check.Name}");
        await WriteAsync(Path.Combine(dir, "checks.json"), checks, ct);
        Console.WriteLine($"SELF-CHECK: {checks.Count(c => c.Passed)}/{checks.Count}; evidence={dir}; no provider calls");
        return checks.All(c => c.Passed) ? 0 : 1;
    }

    internal static string Hash(string value) => Hash(Encoding.UTF8.GetBytes(value));
    private static string Hash(byte[] value) => Convert.ToHexString(SHA256.HashData(value));
    private static T Read<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) ?? throw new InvalidDataException("Empty JSON.");
    private static Task WriteAsync<T>(string path, T value, CancellationToken ct) => File.WriteAllTextAsync(path, JsonSerializer.Serialize(value, Json), ct);
}

internal sealed class RecordingClient(IChatClient inner, string directory, Func<int, string>? requestContext = null, Action<int, ChatOptions>? configureRequest = null, int maximumOutputTokens = 8192) : IChatClient
{
    private int _calls;
    internal static void Timeline(string dir, string stage, string? detail = null) => File.AppendAllText(
        Path.Combine(dir, "timeline.jsonl"), JsonSerializer.Serialize(new { At = DateTimeOffset.UtcNow, Stage = stage, Detail = detail }) + "\n");
    private ChatMessage[] PrepareMessages(IEnumerable<ChatMessage> messages)
    {
        var snapshot = messages.ToArray();
        return requestContext is null ? snapshot : [.. snapshot, new ChatMessage(ChatRole.User, requestContext(_calls + 1))];
    }

    private async Task RecordAsync(IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken ct)
    {
        if (++_calls > 12) throw new InvalidOperationException("Model call budget exceeded.");
        var snapshot = messages.Select(m => new
        {
            Role = m.Role.ToString(), m.Text,
            Calls = m.Contents.OfType<FunctionCallContent>().Select(c => new { c.CallId, c.Name, c.Arguments }),
            Results = m.Contents.OfType<FunctionResultContent>().Select(r => new { r.CallId, r.Result }),
        });
        await File.WriteAllTextAsync(Path.Combine(directory, $"request-{_calls:D2}.json"), JsonSerializer.Serialize(new
        {
            Messages = snapshot, options?.MaxOutputTokens, Temperature = options?.Temperature,
            Tools = options.ReadToolDeclarations(), options?.AdditionalProperties,
        }, Program.Json), ct);
        Timeline(directory, "model-start", _calls.ToString());
    }

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        options = options?.Clone() ?? new ChatOptions(); options.MaxOutputTokens = Math.Min(options.MaxOutputTokens ?? maximumOutputTokens, maximumOutputTokens);
        var snapshot = PrepareMessages(messages);
        configureRequest?.Invoke(_calls + 1, options);
        await RecordAsync(snapshot, options, cancellationToken);
        var completed = false;
        try
        {
            var result = await inner.GetResponseAsync(snapshot, options, cancellationToken);
            completed = true;
            return result;
        }
        finally { Timeline(directory, completed ? "model-completed" : "model-interrupted", _calls.ToString()); }
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        options = options?.Clone() ?? new ChatOptions(); options.MaxOutputTokens = Math.Min(options.MaxOutputTokens ?? maximumOutputTokens, maximumOutputTokens);
        var snapshot = PrepareMessages(messages);
        configureRequest?.Invoke(_calls + 1, options);
        await RecordAsync(snapshot, options, cancellationToken);
        var completed = false;
        try
        {
            await foreach (var update in inner.GetStreamingResponseAsync(snapshot, options, cancellationToken)) yield return update;
            completed = true;
        }
        finally { Timeline(directory, completed ? "model-completed" : "model-interrupted", _calls.ToString()); }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => inner.GetService(serviceType, serviceKey);
    public void Dispose() => inner.Dispose();
}
