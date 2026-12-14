using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Dougong.Agent;
using Dougong.Ai;
using Dougong.Evolution;

namespace Dougong.Evolution.Experiment;

/// <summary>A pinned real regression, kept separate from the consumed CSV suite.</summary>
internal static partial class HistoricalExperiment
{
    private const string Before = "0b1e34399ea436ad79c3d2e7b1bd76ba4f0b7d5c";
    private const string After = "d0b0c855e2da74a32d60be2b25165d91646b1efa";
    private const string SourcePath = "src/Dougong.Agent/SkillDiscovery.cs";
    private const string System = "Repair the provided historical .NET source using only the provided tools. Load the applicable skill before editing. Preserve existing public APIs. You have only 12 tool rounds. After loading the skill, use search_source first to locate relevant symbols; do not read the entire file page by page. Batch independent searches or reads in one response where possible, then read only the relevant numbered ranges. Use public verification after making a complete repair; the host has already established that the original source fails. Prefer replace_lines with the current sourceHash and inclusive line numbers; after any edit use the returned hash and re-read shifted ranges. Exact replace_text is also available; on mismatch re-read instead of guessing punctuation or comments. Finish by running verify_examples. Do not inspect or access host files.";
    internal const string Contract = "Repair SkillDiscovery.cs: discovery must not advertise a skill as model-invocable when its frontmatter cannot be completely read within the existing bounded header scan. A user reported that a long frontmatter containing disable-model-invocation: true is advertised despite the switch. Preserve normal enabled/disabled skills, directory and flat-file discovery, and large bodies with small valid headers or no header. Keep bounded header scanning (4096 bytes); do not read whole files during discovery. Only SkillDiscovery.cs may change. Public examples are available through verify_examples (at most twice). Final acceptance uses separate host-owned cases. Build success alone is insufficient.";
    private const string Skill = """
        ---
        name: repository-repair
        description: Repair a repository regression while preserving its existing contracts.
        ---
        Read the task and affected source. Trace the input to the incorrect behavior. Make a minimal general repair, preserve public contracts and resource bounds, and run the public examples. Use their actual results to correct failures before finishing. Do not infer behavioral success from compilation alone.
        """;
    private const string Project = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework>
            <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
            <EnableDefaultCompileItems>false</EnableDefaultCompileItems><IsPackable>false</IsPackable>
          </PropertyGroup>
          <ItemGroup><Compile Include="SkillDiscovery.cs"/><Compile Include="Driver.cs"/></ItemGroup>
        </Project>
        """;

    // This driver is never exposed by the model's file tool. Each check uses a fresh directory.
    // The submitted source is copied into a fresh host build before final acceptance.
    private const string Driver = """"
        using Dougong.Agent;
        using System.Text.Json;
        var split = args[0];
        // Compile a pre-existing consumer contract as well as the implementation.
        var (apiMetadata, apiBody) = SkillFrontmatter.Split("plain body");
        if (!apiMetadata.ModelInvocable || apiBody != "plain body") throw new InvalidOperationException("Split API regression");
        var checks = new List<object>();
        void Check(string id, string text, bool? expected, bool flat = false)
        {
            var root = Path.Combine(Path.GetTempPath(), "dougong-history-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var file = flat ? Path.Combine(root, "sample.md") : Path.Combine(root, "sample", "SKILL.md");
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, text, new System.Text.UTF8Encoding(false));
                var found = new SkillDiscovery([new SkillRoot(100, "test", root)]).Discover().Skills;
                bool passed = expected is null ? found.Count == 0 || found.Count == 1 && !found[0].ModelInvocable : found.Count == 1 && found[0].ModelInvocable == expected;
                checks.Add(new { Name = id, Passed = passed, Expected = expected?.ToString() ?? "absent-or-model-disabled", Actual = found.Count == 0 ? "skipped" : found[0].ModelInvocable.ToString() });
            }
            finally { Directory.Delete(root, true); }
        }
        if (split == "public")
        {
            Check("oversized-disabled", "---\ndescription: " + new string('x', 5000) + "\ndisable-model-invocation: true\n---\nbody", null);
            Check("ordinary-enabled", "---\ndescription: normal\n---\nbody", true);
            Check("ordinary-disabled", "---\ndisable-model-invocation: true\n---\nbody", false);
        }
        else if (split == "holdout")
        {
            Check("unicode-byte-limit", "---\ndescription: " + new string('界', 1700) + "\ndisable-model-invocation: true\n---\nbody", null);
            Check("crlf-flat-file", "---\r\ndescription: " + new string('q', 6000) + "\r\ndisable-model-invocation: true\r\n---\r\nbody", null, true);
            Check("unterminated-small", "---\ndescription: unfinished\ndisable-model-invocation: true\n", null);
            Check("small-header-large-body", "---\ndescription: normal\n---\n" + new string('b', 20000), true);
            Check("headerless-large-body", new string('b', 20000), true, true);
            Check("disabled-small-large-body", "---\ndisable-model-invocation: true\n---\n" + new string('b', 20000), false);
        }
        else throw new ArgumentException("Unknown split");
        Console.WriteLine(JsonSerializer.Serialize(checks));
        """";

    internal static async Task<int> RunAsync(bool model, CancellationToken ct)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Dougong.slnx"))) root = root.Parent;
        if (root is null) throw new IOException("Repository root missing");
        var dir = Path.Combine(root.FullName, "artifacts", "evolution", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-history-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var oldSource = await GitAsync(root.FullName, ["show", Before + ":" + SourcePath], ct);
        var fixedSource = await GitAsync(root.FullName, ["show", After + ":" + SourcePath], ct);
        var manifest = new
        {
            Schema = "historical-regression.v1", Before, After, SourcePath,
            BeforeBlob = (await GitAsync(root.FullName, ["rev-parse", Before + ":" + SourcePath], ct)).Trim(),
            AfterBlob = (await GitAsync(root.FullName, ["rev-parse", After + ":" + SourcePath], ct)).Trim(),
            BeforeHash = Program.Hash(oldSource), AfterHash = Program.Hash(fixedSource),
            SuiteHash = Program.Hash(Driver), ContractHash = Program.Hash(Contract), SkillHash = Program.Hash(Skill),
            RunnerHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(typeof(Program).Assembly.Location, ct))),
            AgentHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(typeof(LoopAgentRuntime).Assembly.Location, ct))),
            AiHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(typeof(ChatClientFactory).Assembly.Location, ct))),
            StartedAt = DateTimeOffset.UtcNow, ModelRequested = model,
            WorkflowVersion, WorkflowPolicyHash = Program.Hash(WorkflowPolicy),
        };
        await SaveAsync(dir, "manifest.json", manifest, ct);
        Console.WriteLine("HISTORY: " + dir);
        var controls = new List<object>();
        var toolChecks = await CheckToolsAsync(Path.Combine(dir, "tool-controls"), ct);
        await SaveAsync(dir, "tool-checks.json", toolChecks, ct);
        var valid = toolChecks.All(x => x.Passed);
        // Deliberately mutated negative control, explicitly distinct from real history.
        var blanketDisabled = fixedSource.Replace("ModelInvocable: metadata.ModelInvocable,", "ModelInvocable: false,", StringComparison.Ordinal);
        foreach (var (name, source) in new[] { ("before", oldSource), ("fixed", fixedSource), ("synthetic-blanket-disabled", blanketDisabled) })
        {
            var workspace = Path.Combine(dir, name);
            await PrepareAsync(workspace, source, ct);
            foreach (var split in new[] { "public", "holdout" })
            {
                var result = await VerifyAsync(workspace, split, ct);
                var failed = result.Count(x => !x.Passed);
                var expected = name == "fixed" ? 0 : name == "before" ? (split == "public" ? 1 : 3) : split == "public" ? 1 : 2;
                valid &= failed == expected;
                controls.Add(new { Revision = name, Split = split, ExpectedFailures = expected, Checks = result });
                Console.WriteLine($"CONTROL {name} {split}: {result.Length - failed}/{result.Length}");
            }
        }
        await SaveAsync(dir, "controls.json", new { Passed = valid, Controls = controls }, ct);
        if (!valid) return 2;
        if (!model) return 0;
        return await RepairAsync(dir, oldSource, ct);
    }

    private static async Task<int> RepairAsync(string dir, string source, CancellationToken ct)
    {
        var work = Path.Combine(dir, "repair", "workspace");
        await PrepareAsync(work, source, ct);
        return await RunRepairSessionAsync(dir, source, Contract, new RepairState(work), async (submitted, token) =>
        {
            var sealedWork = Path.Combine(dir, "sealed-submission");
            await PrepareAsync(sealedWork, submitted, token);
            return [.. await VerifyAsync(sealedWork, "public", token), .. await VerifyAsync(sealedWork, "holdout", token)];
        }, ct);
    }

    private static async Task<int> RunRepairSessionAsync(string dir, string source, string contract, RepairState state,
        Func<string, CancellationToken, Task<HistoricalCheck[]>> sealAndVerify, CancellationToken ct, string? taskId = null, string? skillText = null, string? workflowPolicy = null, bool bareModel = false, PinnedSkillSession? pinnedSkill = null, PinnedHarnessSession? pinnedHarness = null)
    {
        var error = ChatClientFactory.TryResolve(null, out var catalog, out _);
        if (error is not null || catalog is null) throw new ArgumentException("Configure provider before history-run");
        var config = catalog.Selected;
        if (config.Model != "mimo-v2.6-flash" || config.Protocol != ChatProtocol.AnthropicMessages || config.ReasoningEffort is not null)
            throw new ArgumentException("history-run requires mimo-v2.6-flash / Anthropic / no reasoning_effort; thinking is explicitly disabled");
        var work = state.Work;
        Directory.CreateDirectory(Path.GetDirectoryName(work)!);
        var log = Path.GetDirectoryName(work)!;
        var skills = Path.Combine(log, "skills");
        if (!bareModel && pinnedSkill is null && pinnedHarness is null)
        {
            Directory.CreateDirectory(Path.Combine(skills, "repository-repair"));
            await File.WriteAllTextAsync(Path.Combine(skills, "repository-repair", "SKILL.md"), skillText ?? Skill, ct);
        }
        var id = pinnedHarness?.Binding.SessionId ?? Guid.NewGuid().ToString("N");
        await using var store = await JsonlAgentStore.OpenAsync(Path.Combine(log, "session.jsonl"), id, ct);
        var dispatcher = new ToolDispatcher(new ExperimentApprover(), sessionId: id, turnId: "repair", workspace: work, store: store);
        var initialHash = Program.Hash(source);
        var repairTools = new[] { "read_file", "search_source", "replace_lines", "replace_text", "build", "verify_examples" };
        var names = state.AtomicEdits ? repairTools.Append("apply_edits") : repairTools.AsEnumerable();
        if (state.TerminalSubmission) names = names.Append("submit_source");
        if (state.ReadFirst) names = ["read_file","apply_edits","submit_source"];
        else if (state.TransactionalActions) names = ["apply_edits","submit_source"];
        var availableTools = names.Select(name => FinalGate(SourceValidationGate(new RepairTool(name, state), state), state)).ToArray();
        if (pinnedHarness is null) foreach (var tool in availableTools) dispatcher.Register(tool);
        var discovery = new SkillDiscovery([new SkillRoot(100, "experiment", skills)]);
        if (!bareModel && pinnedHarness is null) dispatcher.Register(FinalGate(pinnedSkill?.CreateTool() ?? new SkillTool(discovery), state));
        string BarePrompt(string text) => bareModel || pinnedHarness is not null ? text.Replace("Load the applicable skill before editing. ", "", StringComparison.Ordinal)
            .Replace("After loading the skill, ", "", StringComparison.Ordinal).Replace("Load the applicable skill once. ", "", StringComparison.Ordinal) : text;
        var hostSystem = state.TransactionalActions
            ? "Repair the supplied .NET file. Its complete numbered source and hash are already present. No search or file reads are available. Call the single declared function now without prose. In edit phase apply_edits takes source_hash and edits with 1-based inclusive start_line, end_line and new_text. Group all changes together against that exact snapshot. Preserve unrelated code. Public verification runs automatically. In handoff phase call submit_source with the current hash. Only the independent host decides success."
            : BarePrompt(RepairSystem(state.TerminalSubmission));
        if (state.ReadFirst)
            hostSystem = "Use the single declared tool at each step. Read the target pages, then apply_edits with the returned sourceHash as source_hash and all inclusive numbered ranges in one transaction. Public verification is automatic. Finally call submit_source with the committed hash. No prose.";
        var actualSystem = pinnedHarness is null ? hostSystem + (pinnedSkill is null ? "" : "\n" + pinnedSkill.CatalogText)
            : string.Join("\n\n", new[] { hostSystem }.Concat(pinnedHarness.Bundle.Assets.Where(a => a.Kind == HarnessAssetKind.SystemPrompt).Select(a => a.Content)));
        if (state.ContractAuditRequired) state.ReviewContract = (text, token) => ReviewContractWithModelAsync(state, text, log, config, token);
        var ledger = new UsageLedger();
        using var http = new HttpClient(new TransportTraceHandler(log, new SocketsHttpHandler(), "disabled", state.RequireAction, state.Directed, state.ReadFirst)) { Timeout = TimeSpan.FromMinutes(5) };
        using var client = new RecordingClient(new UsageRecordingChatClient(ChatClientFactory.Create(config, http), ledger, id, config.Name, config.Model, config.Protocol), log, call =>
        {
            state.CurrentRequest = call;
            state.SubmissionPhase = state.Directed && state.CheckedEdit is not null && (state.LastPassHash == state.CheckedEdit.SourceHash || state.Verifications >= 2) || state.ClosureActive || state.FinalRequestOnly && (call >= state.SubmitAtRequest - state.ContractReviewCalls || state.RepairClock?.Elapsed.TotalSeconds >= state.SubmitAfterSeconds);
            var currentHash = Program.Hash(File.ReadAllText(Path.Combine(work, state.TargetFile)));
            var hint = BarePrompt(ExperimentWorkflowHint(workflowPolicy, call, currentHash != initialHash, state.LastPassHash == currentHash, state.Verifications, currentHash, state.TerminalSubmission));
            if (state.TransactionalActions && state.SubmissionPhase)
                hint = $"Call submit_source now with source_hash {currentHash}.";
            if (state.Directed && !state.SubmissionPhase)
                hint = $"Request {call}/12. Current source_hash: {currentHash}. Use one complete apply_edits against the latest committed lines. Builds left: {2-state.Builds}. Public runs left: {2-state.Verifications}.";
            if (state.Reading) hint = $"Call read_file with path={state.TargetFile} and start_line={state.NextPage}.";
            hint = AdaptiveCompletionHint(state, currentHash, hint);
            if (state.SubmitAfterSeconds != int.MaxValue)
                hint += $"\nHost wall-clock: {state.RepairClock?.Elapsed.TotalSeconds:F1}/{state.RepairSeconds} seconds. "
                    + (state.SubmissionPhase ? $"SUBMISSION PHASE: only submit_source is available. Submit current source_hash {currentHash} now as your only call; do not claim success." : $"Repair phase ends at {state.SubmitAfterSeconds} seconds or request {state.SubmitAtRequest}; reserve time for explicit submission. Continue with focused edits and checks.");
            if (state.ContractAuditRequired) hint += $"\nShared model budget: {call} repair requests plus {state.ContractReviewCalls} actual contract-review calls out of12. Contract-review findings are feedback, not a behavioral pass. Reserve the remaining calls for committed submission.";
            return hint;
        }, (call, options) =>
        {
            if (state.ContractAuditRequired && call + state.ContractReviewCalls > 12) throw new InvalidOperationException("Shared repair/review model-call budget exhausted");
            ConfigureFinalRequest(state, call, options);
        });
        var observedClient = state.ReadFirst ? new ReadFirstClient(client,state,log) : state.LiveCapture?.WrapClient(client) ?? client;
        IAgentRuntime runtime = pinnedHarness is null
            ? new LoopAgentRuntime(observedClient, dispatcher, new FixedStoreAccessor(store)) { SystemPrompt = actualSystem, Skills = bareModel || pinnedSkill is not null ? null : discovery }
            : pinnedHarness.CreateRuntime(observedClient, availableTools, new ExperimentApprover(), store, hostSystem);
        if (state.LiveCapture is not null) runtime = state.LiveCapture.WrapRuntime(runtime);
        await SaveAsync(dir, "model-profile.json", new { FinalRequestPolicy = state.SubmitAfterSeconds != int.MaxValue ? "clock-reserved-submit.v2" : state.FinalRequestOnly ? "last-request-submit-only.v1" : "advisory.v1", DiagnosticContextPolicy = state.DiagnosticContext ? "compiler-code-context.v1" : "none", CompilationPolicy = state.CompileCandidate is null ? "syntax-only.v1" : PrecommitCompilationPolicyVersion, WorkflowCondition = workflowPolicy is null ? "current" : "compile-first", HarnessVersion = pinnedHarness?.Binding.Version, HarnessContext = pinnedHarness?.Context, HarnessTools = pinnedHarness?.Tools, HarnessCompletion = pinnedHarness?.Completion, BareModel = bareModel, SkillHash = bareModel || pinnedHarness is not null ? null : Program.Hash(skillText ?? Skill), config.Model, config.Protocol, ProviderOrigin = new Uri(config.BaseUrl).GetLeftPart(UriPartial.Path), ThinkingMode = "disabled", SyntaxPolicy = state.SyntaxGuard ? SyntaxPolicyVersion : "none", WireArgumentPolicy = "strict-unique-properties.v1", EditPolicy = state.AtomicEdits ? "atomic-edits.v1" : "single-range.v2", Seconds = state.RepairSeconds, state.SubmitAfterSeconds, state.SubmitAtRequest, Rounds = 12, ModelCalls = 12, PublicVerifications = 2, SubmissionPolicy = state.TerminalSubmission ? SubmissionPolicyVersion : "native-completion.v1", SystemHash = Program.Hash(actualSystem), WorkflowVersion = workflowPolicy is null ? state.TerminalSubmission ? TerminalWorkflowVersion : WorkflowVersion : CompileFirstWorkflowVersion, WorkflowPolicyHash = Program.Hash(workflowPolicy ?? (state.TerminalSubmission ? TerminalWorkflowPolicy : WorkflowPolicy)) }, ct);
        await SaveAsync(dir, "tool-execution-policy.json", new { Profile = state.ReadFirst ? ReadFirstProfile : state.SurfaceEnabled ? SurfaceProfile : state.TransactionalActions ? TransactionProfile : state.Directed ? DirectedProfile : state.RequireAction ? ActionsProfile : state.StageChecks is not null ? GuardProfile : state.BoundaryFeedback ? BoundaryProfile : state.CompactContractReview ? CompactContractProfile : state.ContractAuditRequired ? ContractValidationProfile : state.SourceValidationRequired ? SourceValidationProfile : "tools", state.SourceValidationRequired, state.ContractAuditRequired, state.CompactContractReview, state.EarlyPublicFeedback, state.AdaptiveReview, state.PreloadSource, state.TransactionalContractEvidence,
            ReliableHandoff = state.ReliableHandoff ? ReliableHandoffPolicy : null,
            BoundToHarness = pinnedHarness?.Binding.Version, ForceVerificationAtRequest = state.SourceValidationRequired ? 8 : (int?)null,
            VerificationBudget = 2, LockEditsAfterVerificationBudget = state.SourceValidationRequired || state.StageChecks is not null }, ct);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(state.RepairSeconds));
        var events = new List<AgentEvent>();
        string? failure = null;
        SubmissionDecision? submissionDecision = null;
        var clock = Stopwatch.StartNew();
        state.RepairClock = clock;
        try
        {
            submissionDecision = await ObserveWithHandoffAsync(runtime, new AgentRunRequest(id, "repair", [], InitialHarnessContext(state, source, contract), 12), state, store, log, events, deadline.Token);
        }
        catch (Exception ex) { failure = ex.GetType().Name; }
        clock.Stop();
        failure ??= state.CompilationInfrastructureFailure;
        var loaded = events.OfType<AgentEvent.ToolCallCompleted>().Any(e => Program.IsSkillLoad(e.Result, "repository-repair"));
        var outcome = events.OfType<AgentEvent.RunFinished>().LastOrDefault()?.Outcome;
        var finalSource = submissionDecision?.Accepted == true
            ? await ReadSubmittedSourceAsync(state.Submission!, ct)
            : await File.ReadAllTextAsync(Path.Combine(work, state.TargetFile), ct);
        var finalHash = Program.Hash(finalSource);
        // Seal the submission before running any hidden acceptance. No model calls occur afterwards.
        await SaveAsync(dir, "submission.json", new { SourceHash = finalHash, SkillLoaded = loaded, Outcome = submissionDecision?.Accepted == true ? "Submitted" : outcome?.ToString(), NativeOutcome = outcome?.ToString(), SubmissionPolicy = state.TerminalSubmission ? SubmissionPolicyVersion : "native-completion.v1", SubmissionDecision = submissionDecision, state.SourceValidationRequired, state.SourceValidation,
            state.ContractAuditRequired, state.ContractReviewCalls, state.ContractReview, state.ReliableHandoff, state.ClosureAttempts, state.EditContract,
            Failure = failure, ElapsedSeconds = clock.Elapsed.TotalSeconds, Usage = ledger.Records.ToArray() }, CancellationToken.None);
        HistoricalCheck[] acceptance = [];
        var completed = CanScoreRepair(state.TerminalSubmission, loaded || bareModel || pinnedHarness is not null, failure, outcome, submissionDecision);
        if (completed)
        {
            acceptance = await sealAndVerify(finalSource, ct);
        }
        if (state.LiveCapture is not null)
        {
            long first = 0, last = 0;
            await foreach (var row in store.ReadCommittedAsync(CancellationToken.None)) { if (first == 0) first = row.Sequence; last = row.Sequence; }
            await SaveAsync(dir, "live-store-range.json", new { SessionId = id, FirstSequence = first, LastSequence = last,
                StorePath = Path.Combine(log, "session.jsonl"), SourceTextPath = Path.Combine(log, "stopped-source.cs") }, CancellationToken.None);
        }
        var status = !completed ? "infrastructure-failed" : acceptance.Length > 0 && acceptance.All(x => x.Passed) ? "passed" : "task-failed";
        await SaveAsync(dir, "report.json", new { Schema = state.TerminalSubmission ? "historical-repair.v2" : "historical-repair.v1", SubmissionDecision = submissionDecision, TaskId = taskId, Status = status, SourceHash = finalHash, SkillLoaded = loaded, state.Verifications, PublicPassForFinalSource = state.LastPassHash == finalHash, Checks = acceptance, Conclusion = "Single task-local repair; no cross-task Skill improvement or activation claim." }, CancellationToken.None);
        Console.WriteLine($"HISTORY RESULT: {status}; {acceptance.Count(x => x.Passed)}/{acceptance.Length}; skill={loaded}");
        return status == "passed" ? 0 : status == "task-failed" ? 1 : 2;
    }

    private static async Task<string> GitAsync(string cwd, string[] args, CancellationToken ct)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var process = Process.Start(start) ?? throw new IOException("git unavailable");
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        var result = await output;
        await error;
        if (process.ExitCode != 0) throw new IOException("Pinned historical source missing");
        return result;
    }

    internal static async Task PrepareAsync(string work, string source, CancellationToken ct)
    {
        Directory.CreateDirectory(work);
        await File.WriteAllTextAsync(Path.Combine(work, "HistoryTask.csproj"), Project, ct);
        await File.WriteAllTextAsync(Path.Combine(work, "SkillDiscovery.cs"), source, ct);
        await File.WriteAllTextAsync(Path.Combine(work, "Driver.cs"), Driver, ct);
        await File.WriteAllTextAsync(Path.Combine(work, "task.md"), Contract, ct);
        var restore = await Execution.ProcessAsync(work, ["restore", "HistoryTask.csproj", "--ignore-failed-sources", "--nologo"], 60, ct);
        if (restore.ExitCode != 0) throw new IOException("Historical restore failed");
    }

    internal sealed record HistoricalCheck(string Name, bool Passed, string Expected, string Actual);
    internal static async Task<HistoricalCheck[]> VerifyAsync(string work, string split, CancellationToken ct)
    {
        var build = await Execution.ProcessAsync(work, ["build", "HistoryTask.csproj", "--no-restore", "--nologo", "-v", "quiet"], 60, ct);
        await File.WriteAllTextAsync(Path.Combine(work, "build.txt"), build.Output, ct);
        if (build.ExitCode != 0) return [new("build", false, "compiled", build.Output)];
        var run = await Execution.ProcessAsync(work, [Path.Combine(work, "bin", "Debug", "net11.0", "HistoryTask.dll"), split], 10, ct);
        await File.WriteAllTextAsync(Path.Combine(work, split + "-process.txt"), run.Output, ct);
        if (run.ExitCode != 0) return [new("execution", false, "exit-0", run.Output)];
        var checks = JsonSerializer.Deserialize<HistoricalCheck[]>(run.Output, Program.Json) ?? throw new InvalidDataException("Missing acceptance output");
        string[] names = split == "public" ? ["oversized-disabled", "ordinary-enabled", "ordinary-disabled"] : ["unicode-byte-limit", "crlf-flat-file", "unterminated-small", "small-header-large-body", "headerless-large-body", "disabled-small-large-body"];
        if (!checks.Select(x => x.Name).SequenceEqual(names)) return [new("output-contract", false, "all expected cases in order", "missing or extra cases")];
        return checks;
    }

    private static async Task<Check[]> CheckToolsAsync(string work, CancellationToken ct)
    {
        Directory.CreateDirectory(work);
        await File.WriteAllTextAsync(Path.Combine(work, "SkillDiscovery.cs"), "alpha\nbeta\nalpha", ct);
        var state = new RepairState(work);
        var dispatcher = new ToolDispatcher(new ExperimentApprover(), workspace: work);
        foreach (var name in new[] { "read_file", "search_source", "replace_lines", "replace_text", "verify_examples" }) dispatcher.Register(FinalGate(new RepairTool(name, state), state));
        Task<ToolDispatchResult> Call(string id, string tool, object arguments) => dispatcher.DispatchAsync(new(id, tool, JsonSerializer.SerializeToElement(arguments)), ct).AsTask();
        static bool Rejected(ToolDispatchResult result) => result.Outcome == ToolCallOutcome.RejectedInvalidArguments || result.Result?.Content.TryGetProperty("error", out _) == true;
        var denied = await Call("path", "read_file", new { path = "Driver.cs" });
        var selector = await Call("selector", "verify_examples", new { split = "holdout" });
        var page = await Call("page", "read_file", new { path = "SkillDiscovery.cs", start_line = 2 });
        var duplicate = await Call("duplicate", "replace_text", new { old_text = "alpha", new_text = "wrong" });
        var edit = await Call("edit", "replace_text", new { old_text = "beta", new_text = "fixed" });
        var invalidPage = await Call("bad-page", "read_file", new { path = "SkillDiscovery.cs", start_line = "bad" });
        var checks = new List<Check> { new("deny-host-driver", Rejected(denied), "host checks cannot be read by file tool"),
            new("deny-hidden-selector", Rejected(selector) && state.Verifications == 0, "no hidden verification selector"),
            new("paged-source", page.Result?.Content.GetProperty("content").GetString() == "2: beta\n3: alpha", "numbered source lines"),
            new("reject-ambiguous-edit", Rejected(duplicate), "exact unique edit required"),
            new("unique-edit", !Rejected(edit) && await File.ReadAllTextAsync(Path.Combine(work, "SkillDiscovery.cs"), ct) == "alpha\nfixed\nalpha", "only intended fragment changes"),
            new("reject-invalid-page", Rejected(invalidPage), "page argument type enforced") };
        checks.AddRange(await CheckSourceEditingAsync(work, ct));
        checks.AddRange(await CheckWorkflowAsync(Path.Combine(work, "workflow-checks"), ct));
        return checks.ToArray();
    }

    private static Task SaveAsync<T>(string dir, string file, T data, CancellationToken ct) => File.WriteAllTextAsync(Path.Combine(dir, file), JsonSerializer.Serialize(data, Program.Json), ct);
    private sealed class RepairState(string work)
    {
        internal string Work { get; } = work;
        internal string TargetFile { get; init; } = "SkillDiscovery.cs";
        internal string ProjectFile { get; init; } = "HistoryTask.csproj";
        internal IReadOnlyList<string> SupportFiles { get; init; } = [];
        internal bool FinalRequestOnly { get; init; }
        internal int RepairSeconds { get; init; } = 180;
        internal int SubmitAfterSeconds { get; init; } = int.MaxValue;
        internal int SubmitAtRequest { get; init; } = 12;
        internal Stopwatch? RepairClock;
        internal bool SubmissionPhase;
        internal int CurrentRequest;
        internal bool DiagnosticContext { get; init; }
        internal Func<string, CancellationToken, Task<HistoricalCheck[]>>? StageChecks { get; init; }
        internal HarnessCheckSnapshot? CheckedEdit;
        internal HistoricalCheck[]? CheckedResults;
        internal Dictionary<string,string[]> PublicSurface { get; init; } = new();
        internal bool ReadFirst { get; init; }
        internal int NextPage = 1;
        internal string? ReadHash;
        internal string? DeclaredAction;
        internal bool Reading => ReadFirst && NextPage != 0 && !SubmissionPhase;
        internal string ActionName => SubmissionPhase ? "submit_source" : Reading ? "read_file" : "apply_edits";
        internal bool SurfaceEnabled { get; init; }
        internal bool TransactionalActions { get; init; }
        internal bool Directed { get; init; }
        internal bool RequireAction { get; init; }
        internal string[] PublicExamples { get; init; } = [];
        internal bool BoundaryFeedback { get; init; }
        internal bool EarlyPublicFeedback { get; init; }
        internal bool AdaptiveReview { get; init; }
        internal bool PreloadSource { get; init; }
        internal bool TransactionalContractEvidence { get; init; }
        internal EditContractReceipt? EditContract;
        internal bool AtomicEdits { get; init; }
        internal bool SyntaxGuard { get; init; }
        internal bool TerminalSubmission { get; init; }
        internal string? SubmissionDirectory { get; init; }
        internal SubmissionReceipt? Submission;
        internal Func<CancellationToken, Task<HistoricalCheck[]>>? VerifyPublic { get; init; }
        internal Func<string, CancellationToken, Task<ProcessResult>>? CompileCandidate { get; init; }
        internal string? CandidateCompileDirectory { get; init; }
        internal JsonElement? LastCandidateCompilation;
        internal string? CompilationInfrastructureFailure;
        internal int Builds;
        internal int Verifications;
        internal string? LastPassHash;
        internal bool SourceValidationRequired { get; init; }
        internal bool SourceValidationPhase;
        internal SourceValidationReceipt? SourceValidation;
        internal bool ContractAuditRequired { get; init; }
        internal bool CompactContractReview { get; init; }
        internal string TaskContract { get; init; } = "";
        internal Func<string, CancellationToken, Task<ContractReviewReceipt>>? ReviewContract;
        internal ContractReviewReceipt? ContractReview;
        internal int ContractReviewCalls;
        internal bool ReliableHandoff { get; init; }
        internal IHarnessExecutableExtension? ExecutionExtension { get; init; }
        internal bool CaptureStoppedCheckpoints { get; init; }
        internal HarnessLiveCapture? LiveCapture { get; init; }
        internal bool ClosureActive;
        internal int ClosureAttempts;
        internal string? ClosureSourceHash;
    }

}
