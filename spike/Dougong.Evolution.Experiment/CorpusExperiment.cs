using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Dougong.Agent;
using Dougong.Ai;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private const string CorpusAdapterVersion = "corpus-adapter.v4";
    private sealed record CorpusTask(JsonElement Definition, string Id, string Target, string BeforeSource, string FixedSource,
        IReadOnlyDictionary<string, string> Support, string Driver, string ProjectText, string Contract, string[] PublicCases, string[] AcceptanceCases);
    private sealed record CorpusTrial(string Task, int Repeat, string Status, string? Outcome, int Passed, int Total, bool PublicPassForFinalSource, string Directory, string Arm = "baseline");

    internal static async Task<int> RunCorpusAsync(bool model, int repeats, CancellationToken ct, string? candidatePath = null, string split = "development", bool expanded = false, bool gateV3 = false, bool transfer = false)
    {
        if (transfer) ValidateTransferSelection(split, model, repeats, candidatePath, expanded, gateV3);
        if (gateV3) ValidateGateV3Selection(split, model, repeats, candidatePath, expanded);
        if (expanded && (split != "development" || candidatePath is not null && !transfer || model && repeats != 2))
            throw new InvalidDataException("Expanded corpus permits only the fixed original-skill development baseline, two repeats; evaluation remains reserved");
        ValidateCorpusSelection(split, model, repeats, null, checkCandidate: false);
        var candidateSkill = candidatePath is null ? null : await ReadCorpusCandidateAsync(candidatePath, ct);
        ValidateCorpusSelection(split, model, repeats, candidateSkill is null ? null : Program.Hash(candidateSkill));
        if (transfer && Program.Hash(candidateSkill!) != ValidationCandidateHash) throw new InvalidDataException("Transfer requires unchanged frozen second candidate");
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "Dougong.slnx"))) repository = repository.Parent;
        if (repository is null) throw new IOException("Repository root missing");
        var root = repository.FullName;
        var corpus = Path.Combine(root, "spike", "Dougong.Evolution.Experiment", gateV3 ? "corpus-gates-v3" : expanded ? "corpus-next" : "corpus");
        var catalogBytes = await File.ReadAllBytesAsync(Path.Combine(corpus, "catalog.json"), ct);
        using var catalog = JsonDocument.Parse(catalogBytes);
        if (gateV3) ValidateGateV3Catalog(catalog.RootElement, ByteHash(catalogBytes));
        if (expanded) ValidateExpandedCatalog(catalog.RootElement, ByteHash(catalogBytes));
        var frozen = catalog.RootElement.GetProperty("FrozenWorkflow");
        var workflowBytes = await File.ReadAllBytesAsync(Path.GetFullPath(Path.Combine(corpus, frozen.GetProperty("SourceFile").GetString()!)), ct);
        if (ByteHash(workflowBytes) != frozen.GetProperty("SourceSha256").GetString()
            || Program.Hash(WorkflowPolicy) != frozen.GetProperty("PolicySha256").GetString()
            || Program.Hash(System) != frozen.GetProperty("SystemHash").GetString()
            || WorkflowVersion != frozen.GetProperty("Version").GetString())
            throw new InvalidDataException("Frozen workflow or static system prompt changed");
        var tasks = catalog.RootElement.GetProperty("Tasks").EnumerateArray()
            .Where(t => t.GetProperty("Split").GetString() == split).Select(t => t.Clone()).ToArray();
        if (tasks.Length != (gateV3 ? 1 : expanded ? 4 : 2) || tasks.Select(t => t.GetProperty("Id").GetString()).Distinct().Count() != tasks.Length)
            throw new InvalidDataException("Expected two distinct tasks in the selected split");
        if (model)
        {
            var error = ChatClientFactory.TryResolve(null, out var providers, out _);
            if (error is not null || providers is null || providers.Selected.Model != "mimo-v2.6-flash"
                || providers.Selected.Protocol != ChatProtocol.AnthropicMessages || providers.Selected.ReasoningEffort is not null)
                throw new ArgumentException("corpus-run requires mimo-v2.6-flash / Anthropic / no reasoning_effort");
        }
        var dir = Path.Combine(root, "artifacts", "evolution", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + (transfer ? "-frozen-transfer-" : gateV3 ? "-gate-v3-baseline-" : expanded ? "-expanded-baseline-" : candidateSkill is not null ? "-corpus-" + split + "-paired-" : model ? "-corpus-baseline-" : "-corpus-adapter-check-") + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        Console.WriteLine("CORPUS ADAPTER: " + dir);
        if (expanded || gateV3) await File.WriteAllBytesAsync(Path.Combine(dir, "catalog.json"), catalogBytes, ct);
        if (candidateSkill is not null)
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "candidate.SKILL.md"), candidateSkill, ct);
            await File.WriteAllTextAsync(Path.Combine(dir, "baseline.SKILL.md"), Skill, ct);
        }
        await SaveAsync(dir, "manifest.json", new
        {
            Schema = "corpus-baseline-manifest.v1", CorpusSet = transfer ? "expanded-transfer.v1" : gateV3 ? "gates-development.v3" : expanded ? "expanded.v1" : "original.v1", CandidateHash = candidateSkill is null ? null : Program.Hash(candidateSkill), CandidateManifest = candidatePath is null ? null : Path.GetFullPath(candidatePath), Order = "odd:baseline,candidate;even:candidate,baseline", SyntaxPolicy = SyntaxPolicyVersion, SyntaxParserHash = ByteHash(await File.ReadAllBytesAsync(typeof(Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree).Assembly.Location, ct)), SyntaxCoreHash = ByteHash(await File.ReadAllBytesAsync(typeof(Microsoft.CodeAnalysis.SyntaxTree).Assembly.Location, ct)), WireArgumentPolicy = "strict-unique-properties.v1", EditPolicy = "atomic-edits.v1", Adapter = CorpusAdapterVersion, Split = split, SelectionPolicy = "development-or-frozen-validation.v1", Repeats = repeats,
            CatalogSha256 = ByteHash(catalogBytes), WorkflowVersion = TerminalWorkflowVersion, WorkflowPolicyHash = Program.Hash(TerminalWorkflowPolicy),
            BaseWorkflowVersion = WorkflowVersion, BaseWorkflowPolicyHash = Program.Hash(WorkflowPolicy), BaseSystemHash = Program.Hash(System),
            SubmissionPolicy = SubmissionPolicyVersion, SystemHash = Program.Hash(RepairSystem(true)), SkillHash = Program.Hash(Skill),
            RunnerHash = ByteHash(await File.ReadAllBytesAsync(typeof(Program).Assembly.Location, ct)),
            AgentHash = ByteHash(await File.ReadAllBytesAsync(typeof(LoopAgentRuntime).Assembly.Location, ct)),
            AiHash = ByteHash(await File.ReadAllBytesAsync(typeof(ChatClientFactory).Assembly.Location, ct)),
            StartedAt = DateTimeOffset.UtcNow, ModelRequested = model, Tasks = tasks,
            Seconds = 180, Rounds = 12, ModelCalls = 12, Builds = 2, PublicVerifications = 2,
        }, ct);
        if (transfer) await FreezeTransferAsync(root, corpus, dir, candidatePath!, ct);
        if (gateV3) await FreezeGateV3Async(root, corpus, dir, ct);
        if (split == "validation")
            await SaveAsync(dir, "validation-plan.json", new { Schema = "frozen-validation-plan.v1", Split = split,
                CandidateHash = ValidationCandidateHash, ParentSkillHash = Program.Hash(Skill), Repeats = 2, ExpectedTrials = 8,
                Tasks = tasks.Select(t => t.GetProperty("Id").GetString()).ToArray(), Order = "AB/BA per task",
                Policy = "Single frozen candidate; no adaptive retries, candidate edits, prompt/tool/budget changes, activation or final-holdout evaluation. Unsubmitted/infrastructure attempts remain unscored.",
                StartedAt = DateTimeOffset.UtcNow }, ct);
        var toolChecks = new List<Check>(await CheckToolsAsync(Path.Combine(dir, "tool-checks"), ct));
        toolChecks.AddRange(await CheckCorpusBoundaryAsync(Path.Combine(dir, "corpus-tool-checks"), ct));
        toolChecks.AddRange(await CheckAtomicEditsAsync(Path.Combine(dir, "atomic-edit-checks"), ct));
        toolChecks.AddRange(await CheckSyntaxEditsAsync(Path.Combine(dir, "syntax-edit-checks"), ct));
        toolChecks.AddRange(await CheckSubmissionAsync(Path.Combine(dir, "submission-checks"), ct));
        await SaveAsync(dir, "tool-checks.json", toolChecks, ct);
        var valid = toolChecks.All(c => c.Passed);
        var loaded = new List<CorpusTask>();
        var controls = new List<object>();
        foreach (var definition in tasks)
        {
            var task = await LoadCorpusTaskAsync(root, corpus, definition, ct, split);
            loaded.Add(task);
            foreach (var (label, source) in new[] { ("before", task.BeforeSource), ("fixed", task.FixedSource) })
            {
                var work = Path.Combine(dir, "controls", task.Id, label);
                await PrepareCorpusAsync(work, task, source, ct);
                foreach (var cases in new[] { "public", "acceptance" })
                {
                    var checks = await VerifyCorpusAsync(work, task, cases, ct);
                    var failures = checks.Where(c => !c.Passed).Select(c => c.Name).ToArray();
                    var expected = label == "before" ? definition.GetProperty("ExpectedBeforeFailures").GetProperty(cases).EnumerateArray().Select(v => v.GetString()!).ToArray() : [];
                    var controlPassed = failures.SequenceEqual(expected);
                    valid &= controlPassed;
                    controls.Add(new { Task = task.Id, Revision = label, Cases = cases, ExpectedFailures = expected, Checks = checks, Passed = controlPassed });
                    Console.WriteLine($"CORPUS CONTROL {task.Id} {label} {cases}: {checks.Count(c => c.Passed)}/{checks.Length}");
                }
            }
        }
        await SaveAsync(dir, "controls.json", new { Passed = valid, Controls = controls }, ct);
        if (!valid) return 2;
        if (!model) return 0;
        if (expanded || gateV3) await File.WriteAllTextAsync(Path.Combine(dir, "baseline.SKILL.md"), Skill, ct);
        var trials = new List<CorpusTrial>();
        Task SaveReport(bool complete) => SaveAsync(dir, "report.json", new
        {
            Schema = candidateSkill is null ? "corpus-development-baseline.v2" : "corpus-" + split + "-paired.v1", SubmissionPolicy = SubmissionPolicyVersion, Adapter = CorpusAdapterVersion, Split = split, SelectionPolicy = "development-or-frozen-validation.v1", Repeats = repeats,
            Complete = complete, ExpectedTrials = loaded.Count * repeats * (candidateSkill is null ? 1 : 2), Trials = trials,
            NativeCompletedTrials = trials.Count(t => t.Outcome == nameof(AgentRunOutcome.Completed)),
            SubmittedTrials = trials.Count(t => t.Outcome == "Submitted"),
            ScoredTrials = trials.Count(t => t.Status is "passed" or "task-failed"),
            SuccessfulTrials = trials.Count(t => t.Status == "passed"),
            Conclusion = split == "validation" ? "Frozen-candidate validation only; no candidate rewriting, activation or final-holdout evaluation." : "Development observations only; no validation/final-holdout model evaluation or activation.",
        }, CancellationToken.None);
        await SaveReport(false);
        foreach (var task in loaded)
        for (var repeat = 1; repeat <= repeats; repeat++)
        foreach (var arm in CorpusArms(repeat, candidateSkill is not null))
        {
            var trialDir = candidateSkill is null ? Path.Combine(dir, task.Id, "repeat-" + repeat) : Path.Combine(dir, task.Id, "repeat-" + repeat, arm);
            var activeSkill = arm == "candidate" ? candidateSkill! : Skill;
            if (candidatePath is not null && await ReadCorpusCandidateAsync(candidatePath, ct) != candidateSkill) throw new InvalidDataException("Candidate mutated after freeze");
            var work = Path.Combine(trialDir, "repair", "workspace");
            Directory.CreateDirectory(trialDir);
            await SaveAsync(trialDir, "task-manifest.json", new { Arm = arm, SkillHash = Program.Hash(activeSkill), Adapter = CorpusAdapterVersion, Task = task.Definition, Repeat = repeat, ContractHash = Program.Hash(task.Contract) }, ct);
            try
            {
                await PrepareCorpusAsync(work, task, task.BeforeSource, ct);
                var state = new RepairState(work)
                {
                    TerminalSubmission = true, SubmissionDirectory = Path.Combine(trialDir, "handoff"), AtomicEdits = true, SyntaxGuard = true, TargetFile = task.Target, ProjectFile = "Fixture.csproj", SupportFiles = task.Support.Keys.ToArray(),
                    VerifyPublic = token => VerifyCorpusAsync(work, task, "public", token),
                };
                await RunRepairSessionAsync(trialDir, task.BeforeSource, task.Contract, state, async (submitted, token) =>
                {
                    var sealedWork = Path.Combine(trialDir, "sealed-submission");
                    await PrepareCorpusAsync(sealedWork, task, submitted, token);
                    return [.. await VerifyCorpusAsync(sealedWork, task, "public", token), .. await VerifyCorpusAsync(sealedWork, task, "acceptance", token)];
                }, ct, task.Id, activeSkill);
                using var result = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(trialDir, "report.json"), ct));
                using var submission = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(trialDir, "submission.json"), ct));
                var r = result.RootElement;
                var checks = r.GetProperty("Checks").EnumerateArray().ToArray();
                trials.Add(new(task.Id, repeat, r.GetProperty("Status").GetString()!, submission.RootElement.GetProperty("Outcome").GetString(),
                    checks.Count(c => c.GetProperty("Passed").GetBoolean()), checks.Length, r.GetProperty("PublicPassForFinalSource").GetBoolean(), trialDir, arm));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await SaveAsync(trialDir, "adapter-error.json", new { Failure = ex.GetType().Name }, CancellationToken.None);
                trials.Add(new(task.Id, repeat, "adapter-infrastructure-failed", null, 0, 0, false, trialDir, arm));
            }
            await SaveReport(false);
            Console.WriteLine($"CORPUS TRIAL {task.Id} #{repeat} {arm}: {trials[^1].Status}; {trials[^1].Passed}/{trials[^1].Total}");
        }
        await SaveReport(true);
        return trials.Any(t => t.Status is "infrastructure-failed" or "adapter-infrastructure-failed") ? 2 : trials.All(t => t.Status == "passed") ? 0 : 1;
    }

    private static string ByteHash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    private static async Task<CorpusTask> LoadCorpusTaskAsync(string root, string corpus, JsonElement task, CancellationToken ct, string split = "development")
    {
        if (split is not ("development" or "validation") || task.GetProperty("Split").GetString() != split) throw new InvalidDataException("Task does not belong to the permitted split");
        async Task<string> Pinned(string revision, JsonElement pin)
        {
            var path = pin.GetProperty("Path").GetString()!;
            var text = await GitAsync(root, ["show", revision + ":" + path], ct);
            var blob = (await GitAsync(root, ["rev-parse", revision + ":" + path], ct)).Trim();
            if (blob != pin.GetProperty("Blob").GetString() || Program.Hash(text) != pin.GetProperty("Sha256").GetString())
                throw new InvalidDataException("Pinned corpus source mismatch");
            return text;
        }
        var before = task.GetProperty("Before").GetString()!;
        var after = task.GetProperty("After").GetString()!;
        if ((await GitAsync(root, ["rev-parse", after + "^"], ct)).Trim() != before) throw new InvalidDataException("Corpus revisions are not adjacent");
        var target = Path.GetFileName(task.GetProperty("TargetBefore").GetProperty("Path").GetString()!);
        var beforeSource = await Pinned(before, task.GetProperty("TargetBefore"));
        var fixedSource = await Pinned(after, task.GetProperty("TargetAfter"));
        var support = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pin in task.GetProperty("SupportFiles").EnumerateArray())
        {
            var name = Path.GetFileName(pin.GetProperty("Path").GetString()!);
            if (name == target || name is "Driver.cs" or "Fixture.csproj" or "task.md") throw new InvalidDataException("Corpus source collision");
            var text = await Pinned(task.GetProperty("SupportRevision").GetString()!, pin);
            if (text != await Pinned(after, pin)) throw new InvalidDataException("Corpus dependency changed across repair");
            support.Add(name, text);
        }
        var driver = await File.ReadAllTextAsync(Path.Combine(corpus, task.GetProperty("Driver").GetString()!), ct);
        if (Program.Hash(driver) != task.GetProperty("DriverSha256").GetString()) throw new InvalidDataException("Corpus driver hash mismatch");
        var project = new XElement("Project", new XAttribute("Sdk", "Microsoft.NET.Sdk"), new XElement("PropertyGroup",
            new XElement("OutputType", "Exe"), new XElement("TargetFramework", "net11.0"), new XElement("ImplicitUsings", "enable"), new XElement("Nullable", "enable"),
            new XElement("TreatWarningsAsErrors", "true"), new XElement("ManagePackageVersionsCentrally", "false"), new XElement("IsPackable", "false"), new XElement("NuGetAudit", "false")),
            new XElement("ItemGroup", task.GetProperty("Packages").EnumerateObject().Select(p => new XElement("PackageReference", new XAttribute("Include", p.Name), new XAttribute("Version", p.Value.GetString()!)))));
        var contract = $"Repair {target}: {task.GetProperty("Contract").GetString()} Only {target} may change. Read-only dependencies are available through read_file. Public examples are available through verify_examples (at most twice). Final acceptance uses separate host-owned cases. Build success alone is insufficient.";
        string[] Cases(string name) => task.GetProperty("Cases").GetProperty(name).EnumerateArray().Select(v => v.GetString()!).ToArray();
        return new(task.Clone(), task.GetProperty("Id").GetString()!, target, beforeSource, fixedSource, support, driver, project.ToString(), contract, Cases("public"), Cases("acceptance"));
    }

    private static async Task PrepareCorpusAsync(string work, CorpusTask task, string target, CancellationToken ct)
    {
        Directory.CreateDirectory(work);
        await File.WriteAllTextAsync(Path.Combine(work, "Directory.Build.props"), "<Project />\n", ct);
        await File.WriteAllTextAsync(Path.Combine(work, "Fixture.csproj"), task.ProjectText, ct);
        await File.WriteAllTextAsync(Path.Combine(work, task.Target), target, ct);
        foreach (var (name, text) in task.Support) await File.WriteAllTextAsync(Path.Combine(work, name), text, ct);
        await File.WriteAllTextAsync(Path.Combine(work, "Driver.cs"), task.Driver, ct);
        await File.WriteAllTextAsync(Path.Combine(work, "task.md"), task.Contract, ct);
        var restored = await Execution.ProcessAsync(work, ["restore", "Fixture.csproj", "--ignore-failed-sources", "--nologo"], 60, ct);
        if (restored.ExitCode != 0) throw new IOException("Corpus fixture restore failed");
    }

    private static async Task<HistoricalCheck[]> VerifyCorpusAsync(string work, CorpusTask task, string cases, CancellationToken ct, bool isolated = false)
    {
        if (cases is not ("public" or "acceptance" or "probe")) throw new ArgumentException("Unknown corpus cases");
        var build = await Execution.ProcessAsync(work, ["build", "Fixture.csproj", "--no-restore", "--nologo", "-v", "quiet"], 60, ct);
        await File.WriteAllTextAsync(Path.Combine(work, "build.txt"), build.Output, ct);
        if (build.ExitCode != 0) return [new("build", false, "compiled", build.Output)];
        if (isolated) return await VerifyGateCasesIndividuallyAsync(work, task, cases, ct);
        var run = await Execution.ProcessAsync(work, [Path.Combine(work, "bin", "Debug", "net11.0", "Fixture.dll"), cases], 20, ct);
        await File.WriteAllTextAsync(Path.Combine(work, cases + "-process.txt"), run.Output, ct);
        if (run.ExitCode != 0) return [new("execution", false, "exit-0", run.Output)];
        var checks = JsonSerializer.Deserialize<HistoricalCheck[]>(run.Output, Program.Json) ?? [];
        var names = cases == "probe" ? task.Definition.GetProperty("Cases").GetProperty("probe").EnumerateArray().Select(v => v.GetString()!).ToArray() : cases == "public" ? task.PublicCases : task.AcceptanceCases;
        return checks.Select(c => c.Name).SequenceEqual(names) ? checks : [new("output-contract", false, "all expected cases in order", "missing or extra cases")];
    }
}
