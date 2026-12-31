using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Host-owned checks run in order in clean clones. Reserved checks run only after the edit is frozen.</summary>
public sealed record HarnessSourceTarget(string Repository, IReadOnlyList<SdkRepositoryCheck> Checks,
    IReadOnlyList<SdkRepositoryCheck> ReservedChecks, ISdkPatchDelivery? Delivery = null)
{
    /// <summary>Discover a single tracked solution and its test projects in the pinned checkout.</summary>
    public static HarnessSourceTarget DotNet(string repository, ISdkPatchDelivery? delivery = null) =>
        new(Path.GetFullPath(repository), [], [], delivery);
}

/// <summary>Supply enrolled tasks for Expert, a trusted source checkout for Meta, or both.</summary>
public sealed record HarnessGoal(string Id, string Description)
{
    public string? BundleName { get; init; }
    public IReadOnlyList<HarnessEvaluationTask> Examples { get; init; } = [];
    public IReadOnlyList<HarnessEvaluationTask> ReservedExamples { get; init; } = [];
    public IReadOnlyList<string> ExportableTools { get; init; } = [];
    public HarnessSourceTarget? Source { get; init; }
    public HarnessOptimizationObjective Objective { get; init; }
    public HarnessPromotionMode Promotion { get; init; } = HarnessPromotionMode.CandidateOnly;
    public string Currency { get; init; } = "USD";
}

public sealed record HarnessGoalResult(string Id, string Stage, AutoHarnessResult? Expert,
    SdkSourceResult? Meta, string? Commit);

public sealed partial class AutoHarness
{
    /// <summary>Route session feedback directly to the enrolled evaluator and trusted SDK checkout.</summary>
    public AutoHarnessOrchestrator Observe(string root, IHarnessDiagnoser diagnoser, HarnessGoal enrollment)
    {
        async Task<HarnessClusterOutcome> Dispatch(HarnessClusterWorkOrder order, CancellationToken ct)
        {
            var route = order.Cluster.Route;
            var description = route == HarnessRoute.Application ? enrollment.Description : enrollment.Description + "\n" + string.Join("\n", order.FailureSummaries);
            var request = enrollment with
            {
                Id = order.ClusterId.ToLowerInvariant(),
                Description = description[..Math.Min(4096, description.Length)],
                Source = route == HarnessRoute.Sdk ? enrollment.Source : null,
                BundleName = route == HarnessRoute.Application ? enrollment.BundleName : null,
                Examples = route != HarnessRoute.Application ? [] : enrollment.Examples.Count > 0
                    ? enrollment.Examples : order.ExtractedTasks.Take(enrollment.ReservedExamples.Count > 0 ? 16 : 32).ToArray(),
                ReservedExamples = route == HarnessRoute.Application ? enrollment.ReservedExamples : []
            };
            var result = await RunGoalAsync(request, ct);
            return new(order.ClusterId, route, order.Cluster.Signal, result.Stage,
                result.Expert?.Evaluation.Reason ?? result.Meta?.Validation.Reason ?? "No reproducible localized failure.",
                result.Expert?.Package ?? result.Meta?.Validation.Directory, result.Meta?.PullRequest,
                result.Expert?.Activation != null);
        }
        return new(root, diagnoser, enrollment.BundleName == null ? null : Dispatch,
            enrollment.Source == null ? null : Dispatch);
    }

    /// <summary>Run once per durable goal identity. A retry resumes delivery from the verified artifact.</summary>
    public async Task<HarnessGoalResult> RunGoalAsync(HarnessGoal goal, CancellationToken ct = default)
    {
        HarnessBundleRules.CheckName(goal.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(goal.Description);
        if (goal.Description.Length > 4096 || goal.Source == null && goal.BundleName == null)
            throw new ArgumentException("Require a bounded goal and an enrolled workspace.");
        goal = goal with { Examples = goal.Examples.ToArray(),
            ReservedExamples = goal.ReservedExamples.ToArray(), ExportableTools = goal.ExportableTools.ToArray() };
        var dir = Directory.CreateDirectory(Path.Combine(deliveryDirectory, "goals", goal.Id)).FullName;
        using var lease = await HarnessFiles.Lock(Path.Combine(dir, "run.lock"), ct);
        var source = goal.Source;
        if (source != null)
        {
            static SdkRepositoryCheck Freeze(SdkRepositoryCheck c) => c with { Arguments = c.Arguments.ToArray() };
            source = source with { Repository = Path.GetFullPath(source.Repository),
                Checks = source.Checks.Select(Freeze).ToArray(), ReservedChecks = source.ReservedChecks.Select(Freeze).ToArray() };
        }
        var fingerprint = HarnessFiles.Hash(JsonSerializer.SerializeToUtf8Bytes(new
        {
            goal = goal with { Source = null }, source?.Repository, source?.Checks, source?.ReservedChecks,
            delivery = source?.Delivery?.GetType().FullName
        }));
        var identity = Path.Combine(dir, "identity");
        if (!File.Exists(identity)) await HarnessFiles.WriteNew(identity, Encoding.UTF8.GetBytes(fingerprint), ct);
        if (await File.ReadAllTextAsync(identity, ct) != fingerprint)
            throw new InvalidOperationException("Goal identity already in use with different inputs.");

        async Task<T> Once<T>(string stage, Func<Task<T>> run) where T : class
        {
            var path = Path.Combine(dir, stage + ".json");
            if (File.Exists(path))
                return JsonSerializer.Deserialize<T>(await File.ReadAllBytesAsync(path, ct), HarnessBundleRules.Json)
                    ?? throw new InvalidDataException("Invalid goal journal.");
            await HarnessFiles.Publish(Path.Combine(dir, "status.json"), new { stage }, ct);
            var value = await run();
            await HarnessFiles.Publish(path, value, CancellationToken.None);
            return value;
        }

        var result = await Once("result", async () =>
        {
            AutoHarnessResult? expert = null;
            if (goal.BundleName is { } name)
            {
                var plan = ExpertPlan(goal, name);
                expert = await Once("expert", () => OptimizeAsync(plan, goal.ExportableTools, ct));
            }
            SdkSourceResult? meta = null;
            string? commit = null;
            if (source != null)
            {
                commit = await Once("commit", async () =>
                {
                    var head = await SdkPatchValidator.Command(source.Repository, "git", ["rev-parse", "HEAD"], 30, ct);
                    if (head.ExitCode != 0) throw new InvalidDataException("Cannot pin repository.");
                    return head.Output.Trim();
                });
                var diagnosis = await Once("diagnosis", () => DiagnoseSource(source, commit, dir, ct));
                if (diagnosis.Failures.Count > 0 && diagnosis.Files.Length > 0)
                {
                    var validator = new SdkPatchValidator(Path.Combine(dir, "patches"));
                    var plan = new SdkPatchValidationPlan(source.Repository, commit, diagnosis.Files, diagnosis.Checks);
                    var generated = await Once("generation", () => new SdkSourceCampaign(optimizer, validator, meter)
                        .RunAsync(plan, diagnosis.Failures.ToDictionary(p => p.Key, p => goal.Description + "\n" + p.Value),
                            60000, ct: ct));
                    meta = generated;
                    if (generated.Validation.Outcome == SdkPatchValidationOutcome.ReviewReady)
                    {
                        var review = await Once("independent", async () =>
                        {
                            var diff = await File.ReadAllBytesAsync(Path.Combine(generated.Validation.Directory, "candidate.diff"), ct);
                            if (HarnessFiles.Hash(diff) != generated.Validation.PatchHash)
                                throw new InvalidDataException("Frozen candidate changed.");
                            return await validator.ValidateAsync(plan with
                            {
                                Checks = [.. diagnosis.Checks, .. diagnosis.Reserved]
                            }, Encoding.UTF8.GetString(diff), ct);
                        });
                        meta = generated with { Validation = review };
                        if (review.Outcome == SdkPatchValidationOutcome.ReviewReady && source.Delivery != null)
                            meta = meta with { PullRequest = await source.Delivery.DeliverAsync(review, ct) };
                    }
                }
            }
            var stage = (source == null || meta?.Validation.Outcome == SdkPatchValidationOutcome.ReviewReady)
                && (expert == null || expert.Package != null) ? "Verified" : "NotValidated";
            return new HarnessGoalResult(goal.Id, stage, expert, meta, commit);
        });
        await HarnessFiles.Publish(Path.Combine(dir, "status.json"), new { result.Stage }, CancellationToken.None);
        return result;
    }

    private static HarnessEvolutionPlan ExpertPlan(HarnessGoal goal, string name)
    {
        static string Key(HarnessEvaluationTask t) =>
            HarnessFiles.Hash(Encoding.UTF8.GetBytes(t.Prompt.ReplaceLineEndings("\n").Trim()));
        var tasks = goal.Examples.OrderBy(Key, StringComparer.Ordinal).ToArray();
        int split = goal.ReservedExamples.Count == 0 ? tasks.Length / 2 : tasks.Length;
        tasks = [.. tasks, .. goal.ReservedExamples];
        if (split is < 2 or > 16 || tasks.Length - split is < 2 or > 16)
            throw new ArgumentException("Require 2..16 distinct examples on each side.");
        return new(name, goal.Id, "agent-goal", tasks[..split], tasks[split..])
        {
            Goal = goal.Description, ValidationEvidenceIds = tasks[split..].Select(Key).ToArray(),
            Currency = goal.Currency, Promotion = goal.Promotion, Objective = goal.Objective,
            MaximumCampaignCost = null, MaximumTaskExecutions = 192,
            Gates = new() { RequireCostMetrics = false }
        };
    }

    private sealed record Diagnosis(string[] Files, Dictionary<string, string> Failures,
        SdkRepositoryCheck[] Checks, SdkRepositoryCheck[] Reserved);

    private static async Task<Diagnosis> DiagnoseSource(HarnessSourceTarget source, string commit, string dir, CancellationToken ct)
    {
        var checkout = Path.Combine(dir, "diagnosis-" + Guid.NewGuid().ToString("N"));
        if (!await SdkPatchValidator.CloneAtCommitAsync(source.Repository, commit, checkout, ct))
            throw new InvalidDataException("Could not reproduce the source snapshot.");
        try
        {
            var tree = await SdkPatchValidator.Command(checkout, "git", ["ls-files", "-z"], 30, ct, 4194304);
            if (tree.ExitCode != 0 || tree.Truncated) throw new InvalidDataException("Incomplete source index.");
            var paths = tree.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            var discover = source.Checks.Count == 0;
            var checks = discover ? DotNetChecks(paths) : source.Checks.ToArray();
            if (!discover && source.ReservedChecks.Count == 0) throw new ArgumentException("Require independent verification.");
            ValidateChecks([.. checks, .. source.ReservedChecks]);
            var failures = new Dictionary<string, string>();
            var development = new List<SdkRepositoryCheck>();
            var reserved = new List<SdkRepositoryCheck>(source.ReservedChecks);
            foreach (var check in checks)
            {
                var run = await SdkPatchValidator.Command(checkout, check.Executable, check.Arguments, check.TimeoutSeconds, ct);
                if (run.TimedOut || run.ExitCode != check.BaselineExpectedExitCode &&
                    !(discover && check.Name != "build" && run.ExitCode == 2))
                    throw new InvalidDataException("Unexpected check outcome: " + check.Name);
                if (discover && check.Name != "build" && run.ExitCode == 0)
                    reserved.Add(check);
                else
                    development.Add(check with { BaselineExpectedExitCode = run.ExitCode });
                if (run.ExitCode == 0) continue;
                var output = HarnessEvidenceRedaction.Redact(run.Output.Replace(checkout, ""));
                failures.Add(check.Name, output[..Math.Min(4000, output.Length)]);
            }
            var files = Locate(paths, failures.Values);
            if (files.Length > 0 && reserved.Count == 0)
                throw new InvalidDataException("No independent suite available for this checkout.");
            return new(files, failures, development.ToArray(), reserved.ToArray());
        }
        finally { OwnedDirectory.Delete(checkout); }
    }

    internal static void ValidateChecks(SdkRepositoryCheck[] checks)
    {
        SdkPatchValidator.ValidateCommands(checks);
        if (checks.Length is < 1 or > 16 || checks.Select(c => JsonSerializer.Serialize(new { c.Executable, c.Arguments }))
                .Distinct(StringComparer.Ordinal).Count() != checks.Length)
            throw new ArgumentException("Require 1..16 distinct host checks.");
    }

    internal static SdkRepositoryCheck[] DotNetChecks(string[] paths)
    {
        var solution = paths.Where(p => !p.Contains('/') && !p.StartsWith('-') &&
            Path.GetExtension(p) is ".slnx" or ".sln").Single();
        var projects = paths.Where(p => p.StartsWith("tests/", StringComparison.Ordinal) &&
            p.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (projects.Length is 0 or > 15) throw new InvalidDataException("Require 1..15 tracked test projects.");
        return [new("build", "dotnet", ["build", solution, "-c", "Release"], TimeoutSeconds: 120),
            .. projects.Select((p, i) => new SdkRepositoryCheck($"test-{i}", "dotnet",
                ["test", "--project", p, "-c", "Release", "--no-build"], TimeoutSeconds: 120))];
    }

    internal static string[] Locate(IEnumerable<string> paths, IEnumerable<string> messages)
    {
        var evidence = string.Join("\n", messages).Replace('\\', '/');
        var symbols = Regex.Matches(evidence, @"[A-Za-z_]\w*").Select(m => m.Value).ToHashSet();
        return paths.Where(p => p.StartsWith("src/", StringComparison.Ordinal) && p.EndsWith(".cs", StringComparison.Ordinal)
                && !p.Contains("/Tests/", StringComparison.OrdinalIgnoreCase))
            .Select(p => (Path: p, Score: evidence.Contains(p, StringComparison.Ordinal) ? 2 :
                symbols.Contains(Path.GetFileNameWithoutExtension(p)) ? 1 : 0))
            .Where(x => x.Score > 0).OrderByDescending(x => x.Score).ThenBy(x => x.Path, StringComparer.Ordinal)
            .Take(6).Select(x => x.Path).ToArray();
    }
}
