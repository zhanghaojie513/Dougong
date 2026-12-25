using System.Text.Json;

namespace Dougong.Evolution;

public sealed record ExecutableHarnessPatchRequest(SdkPatchSource Source, HarnessOptimizationRequest Development);
public sealed record ExecutableHarnessPatchProposal(string Patch, string Hypothesis, IReadOnlyList<string> SourceTaskIds, HarnessResourceUsage Usage);
public interface IExecutableHarnessPatchPlanner
{
    Task<ExecutableHarnessPatchProposal> ProposeAsync(ExecutableHarnessPatchRequest request, CancellationToken cancellationToken);
}
/// <summary>Source, build commands, artifact inventory and evaluation gates are frozen host inputs.</summary>
public sealed record ExecutableHarnessCampaignPlan(string Id, SdkPatchValidationPlan PatchValidation, HarnessEvolutionPlan Evaluation,
    string ArtifactDirectory, string EntryPoint, IReadOnlyList<string> ArtifactFiles)
{
    public string Contract { get; init; } = HarnessExtensionContracts.SubmissionContinuation;
    public string? ReflectionScopeKey { get; init; }
}
public sealed record HarnessDeliveryRequest(string CampaignId, HarnessBundle Bundle, HarnessBundleVersion Version,
    HarnessExtensionReference Extension, string PackagePath, SdkPatchValidationResult PatchValidation, HarnessEvolutionResult Evaluation)
{
    public JsonElement? EvaluationJournal { get; init; }
}
public sealed record HarnessDeliveryReceipt(string Kind, string Location, string PackageHash, string? PullRequestUrl = null);
public interface IHarnessChangeDelivery
{
    /// <summary>Called only after independent behavior acceptance. Hosts own any remote credentials and authorization.</summary>
    Task<HarnessDeliveryReceipt> DeliverAsync(HarnessDeliveryRequest request, CancellationToken cancellationToken);
}
public sealed record ExecutableHarnessCampaignResult(string Id, string Stage, HarnessEvolutionResult? Evaluation,
    HarnessDeliveryReceipt? Delivery, string Reason);

/// <summary>Connects generated executable changes, pinned patch validation, real evaluation and gated delivery.
/// All stages persist. Interrupted evaluations are never silently replayed; only delivery can resume.</summary>
public sealed class ExecutableHarnessCampaign(string root, HarnessBundleStore store, IExecutableHarnessPatchPlanner planner,
    IHarnessBundleEvaluator evaluator, IHarnessChangeDelivery delivery)
{
    private sealed record Candidate(string BundleHash, HarnessExtensionReference Extension, SdkPatchValidationResult Validation);
    public Task<ExecutableHarnessCampaignResult> RunAsync(ExecutableHarnessCampaignPlan plan, CancellationToken ct = default) =>
        RunAsync(plan, ledger: null, ct);

    public async Task<ExecutableHarnessCampaignResult> RunAsync(
        ExecutableHarnessCampaignPlan plan,
        HarnessReflectionLedger? ledger,
        CancellationToken ct = default)
    {
        HarnessBundleRules.CheckName(plan.Id);
        if (Path.IsPathRooted(plan.ArtifactDirectory) || plan.ArtifactDirectory.Split('/', '\\').Any(p => p is ".." or "." or "")
            || plan.ArtifactFiles.Count is < 1 or > 32) throw new ArgumentException("Require bounded relative build artifacts.");
        // Snapshot every mutable collection before any awaited host/model action.
        plan = JsonSerializer.Deserialize<ExecutableHarnessCampaignPlan>(JsonSerializer.Serialize(plan, HarnessBundleRules.Json), HarnessBundleRules.Json)!;
        var directory = Path.Combine(Path.GetFullPath(root), plan.Id); Directory.CreateDirectory(directory);
        await using var lease = new FileStream(Path.Combine(directory, "campaign.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var planPath = Path.Combine(directory, "plan.json"); var planJson = JsonSerializer.Serialize(plan, HarnessBundleRules.Json);
        if (File.Exists(planPath))
        {
            if (await File.ReadAllTextAsync(planPath, ct) != planJson) throw new InvalidOperationException("Campaign identity already belongs to another frozen plan.");
            var final = Path.Combine(directory, "result.json");
            if (File.Exists(final))
            {
                var recorded = JsonSerializer.Deserialize<ExecutableHarnessCampaignResult>(await File.ReadAllTextAsync(final, ct), HarnessBundleRules.Json)!;
                if (recorded.Stage != "DeliveryPending") return recorded;
                var pending = JsonSerializer.Deserialize<HarnessDeliveryRequest>(await File.ReadAllTextAsync(Path.Combine(directory, "delivery-request.json"), ct), HarnessBundleRules.Json)!;
                var receipt = await delivery.DeliverAsync(pending, ct);
                var resumed = recorded with { Stage = "Delivered", Delivery = receipt, Reason = "Accepted change delivered; no task or model replay." };
                await HarnessFiles.Publish(final, resumed, CancellationToken.None); return resumed;
            }
            return new(plan.Id, "Interrupted", null, null, "Existing unfinished campaign retained. Inspect stage and engine journals; freeze a separate batch instead of replacing trials.");
        }
        await File.WriteAllTextAsync(planPath, planJson, ct);
        async Task Stage(string stage, object? details = null) => await HarnessFiles.Publish(Path.Combine(directory, "stage.json"), new { stage, details, at = DateTimeOffset.UtcNow }, CancellationToken.None);
        var candidates = new List<Candidate>(); int round = 0;
        var packages = Path.Combine(Path.GetFullPath(root), "packages");
        var validator = new SdkPatchValidator(Path.Combine(directory, "patches"));
        var scopeKey = string.IsNullOrWhiteSpace(plan.ReflectionScopeKey) ? $"executable:{plan.Evaluation.BundleName}" : plan.ReflectionScopeKey;
        try
        {
            await Stage("CaptureSource");
            var source = await validator.CaptureSourceAsync(plan.PatchValidation.Repository, plan.PatchValidation.BaseCommit, plan.PatchValidation.AllowedFiles, ct);
            await HarnessFiles.Publish(Path.Combine(directory, "source.json"), source, ct);
            var optimizer = new DelegateOptimizer(async (request, token) =>
            {
                var attempt = ++round; await Stage("Generate", new { attempt });
                var proposal = await planner.ProposeAsync(new(source, request), token);
                await HarnessFiles.Publish(Path.Combine(directory, "proposal-" + attempt + ".json"), proposal, CancellationToken.None);
                async Task<HarnessOptimizationProposal> RejectAsync(string reason)
                {
                    if (ledger is not null && !string.IsNullOrWhiteSpace(proposal.Hypothesis))
                    {
                        await ledger.RecordAsync(new HarnessReflectionEntry(
                            Guid.NewGuid().ToString("N"), scopeKey, $"{plan.Id}-r{attempt}",
                            proposal.Hypothesis, reason, false, $"Rejected by executable gate: {reason}",
                            [$"Avoid repeating rejected executable hypothesis: {proposal.Hypothesis}"],
                            DateTimeOffset.UtcNow), token);
                    }
                    return new(request.CurrentBundle, proposal.Hypothesis, proposal.SourceTaskIds ?? [],
                        proposal.Usage ?? new(null, null, plan.Evaluation.Currency)) { RejectionRule = reason };
                }
                if (proposal.Usage is null || proposal.Usage.Currency != plan.Evaluation.Currency || proposal.Usage.Tokens < 0 || proposal.Usage.Cost < 0
                    || plan.Evaluation.MaximumCampaignTokens is not null && proposal.Usage.Tokens is null
                    || plan.Evaluation.MaximumCampaignCost is not null && proposal.Usage.Cost is null) return await RejectAsync("executable-usage");
                if (proposal.SourceTaskIds is null || proposal.SourceTaskIds.Count == 0 || proposal.SourceTaskIds.Any(id => !request.Observations.Any(o => o.TaskId == id))
                    || string.IsNullOrWhiteSpace(proposal.Hypothesis)) return await RejectAsync("executable-grounding");
                await Stage("VerifyPatch", new { attempt });
                SdkPatchValidationResult validation;
                try { validation = await validator.ValidateAsync(plan.PatchValidation, proposal.Patch, token); }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException) { return await RejectAsync("executable-diff"); }
                if (validation.Outcome != SdkPatchValidationOutcome.ReviewReady)
                {
                    await Stage("VerifyPatchFailed", new { attempt, validation.Outcome, validation.Reason, validation.Checks });
                    return await RejectAsync("executable-checks");
                }
                var artifacts = Path.Combine(validation.Directory, "candidate", plan.ArtifactDirectory);
                var extension = await HarnessExtensionPackages.CreateAsync(artifacts, plan.EntryPoint, plan.ArtifactFiles, packages, plan.Contract, token);
                var bundle = HarnessBundleCompiler.Apply(request.CurrentBundle, new(proposal.Hypothesis, [], [
                    new(HarnessAssetKind.ExecutionExtension, "execution", JsonSerializer.Serialize(extension, HarnessBundleRules.Json))]));
                var version = await store.ImportAsync(bundle, token);
                candidates.Add(new(version.ContentHash, extension, validation));
                await HarnessFiles.Publish(Path.Combine(directory, "candidates.json"), candidates, token);
                await Stage("BehaviorEvaluation", new { attempt, version, extension });
                return new(bundle, proposal.Hypothesis, proposal.SourceTaskIds, proposal.Usage);
            });
            await Stage("BaselineEvaluation");
            var result = await new HarnessEvolutionEngine(store, optimizer, evaluator).RunAsync(plan.Evaluation, ct);
            await HarnessFiles.Publish(Path.Combine(directory, "evaluation.json"), result, CancellationToken.None);
            if (result.Outcome is not (HarnessEvolutionOutcome.Promoted or HarnessEvolutionOutcome.ValidatedCandidate) || result.Candidate is null)
            {
                if (ledger is not null)
                {
                    await ledger.RecordAsync(new HarnessReflectionEntry(
                        Guid.NewGuid().ToString("N"), scopeKey, plan.Id,
                        $"Executable campaign {plan.Id}", "NotDelivered", false, result.Reason,
                        [$"Prior executable campaign {plan.Id} failed independent behavior gates: {result.Reason}"],
                        DateTimeOffset.UtcNow), CancellationToken.None);
                }
                var rejected = new ExecutableHarnessCampaignResult(plan.Id, "NotDelivered", result, null, "Independent behavior/resource acceptance did not pass: " + result.Reason);
                await HarnessFiles.Publish(Path.Combine(directory, "result.json"), rejected, CancellationToken.None); await Stage("NotDelivered"); return rejected;
            }
            var selected = candidates.Single(c => c.BundleHash == result.Candidate.ContentHash);
            var acceptedBundle = await store.ReadAsync(result.Candidate, ct);
            var deliveryRequest = new HarnessDeliveryRequest(plan.Id, acceptedBundle, result.Candidate, selected.Extension,
                HarnessExtensionPackages.Resolve(packages, selected.Extension), selected.Validation, result)
                { EvaluationJournal = await store.ReadJournal(result.RunId, ct) };
            await HarnessFiles.Publish(Path.Combine(directory, "delivery-request.json"), deliveryRequest, CancellationToken.None);
            var pendingResult = new ExecutableHarnessCampaignResult(plan.Id, "DeliveryPending", result, null, "Accepted; delivery may resume without reevaluation.");
            await HarnessFiles.Publish(Path.Combine(directory, "result.json"), pendingResult, CancellationToken.None);
            await Stage("Deliver");
            var receipt = await delivery.DeliverAsync(deliveryRequest, ct);
            var completed = pendingResult with { Stage = "Delivered", Delivery = receipt, Reason = "Executable change passed patch and independent behavior gates; delivered." };
            await HarnessFiles.Publish(Path.Combine(directory, "result.json"), completed, CancellationToken.None); await Stage("Delivered", receipt); return completed;
        }
        catch (OperationCanceledException) { await Stage("Interrupted"); throw; }
        catch (Exception ex) { await Stage("Failed", new { type = ex.GetType().Name }); throw; }
    }
    private sealed class DelegateOptimizer(Func<HarnessOptimizationRequest, CancellationToken, Task<HarnessOptimizationProposal>> propose) : IHarnessBundleOptimizer
    { public Task<HarnessOptimizationProposal> ProposeAsync(HarnessOptimizationRequest request, CancellationToken ct) => propose(request, ct); }
}

/// <summary>Local installable package and PR draft materials. Does not claim a remote PR exists.</summary>
public sealed class LocalHarnessChangeDelivery(string root) : IHarnessChangeDelivery
{
    public async Task<HarnessDeliveryReceipt> DeliverAsync(HarnessDeliveryRequest request, CancellationToken ct)
    {
        HarnessBundleRules.CheckName(request.CampaignId);
        if (request.PatchValidation.Outcome != SdkPatchValidationOutcome.ReviewReady
            || request.Evaluation.Outcome is not (HarnessEvolutionOutcome.Promoted or HarnessEvolutionOutcome.ValidatedCandidate)
            || request.Evaluation.Candidate != request.Version) throw new InvalidDataException("Change has not passed acceptance.");
        var reference = JsonSerializer.Deserialize<HarnessExtensionReference>(request.Bundle.Assets.Single(a => a.Kind == HarnessAssetKind.ExecutionExtension).Content, HarnessBundleRules.Json);
        if (reference != request.Extension) throw new InvalidDataException("Delivery bundle/package mismatch.");
        var bundleBytes = JsonSerializer.SerializeToUtf8Bytes(HarnessBundleRules.Freeze(request.Bundle), HarnessBundleRules.Json);
        if (HarnessFiles.Hash(bundleBytes) != request.Version.ContentHash || bundleBytes.Length != request.Version.ByteLength
            || request.EvaluationJournal is not { ValueKind: JsonValueKind.Object } journal
            || !journal.TryGetProperty("result", out var recorded) || recorded.Deserialize<HarnessEvolutionResult>(HarnessBundleRules.Json) != request.Evaluation)
            throw new InvalidDataException("Delivery lacks matching bundle and measured evaluation journal.");
        await HarnessExtensionPackages.VerifyAsync(Path.GetDirectoryName(request.PackagePath)!, request.Extension, ct);
        var packagePath = HarnessExtensionPackages.Resolve(Path.GetDirectoryName(request.PackagePath)!, request.Extension);
        if (Path.GetFullPath(request.PackagePath) != packagePath) throw new InvalidDataException("Noncanonical package path.");
        var packageBytes = await File.ReadAllBytesAsync(packagePath, ct);
        if (HarnessFiles.Hash(packageBytes) != request.Extension.PackageHash) throw new InvalidDataException("Package changed during delivery.");
        var patchPath = Path.Combine(request.PatchValidation.Directory, "candidate.diff");
        if (HarnessFiles.Hash(await File.ReadAllBytesAsync(patchPath, ct)) != request.PatchValidation.PatchHash) throw new InvalidDataException("Patch changed after verification.");
        var directory = Path.Combine(Path.GetFullPath(root), request.CampaignId); Directory.CreateDirectory(directory);
        // Completion marker is published last; repeating delivery is idempotent.
        await File.WriteAllBytesAsync(Path.Combine(directory, request.Extension.PackageHash + ".zip"), packageBytes, ct);
        foreach (var file in new[] { "candidate.diff", "plan.json", "result.json", "review.md" })
            File.Copy(Path.Combine(request.PatchValidation.Directory, file), Path.Combine(directory, "patch-" + file), overwrite: true);
        foreach (var check in request.PatchValidation.Checks)
            File.Copy(check.LogPath, Path.Combine(directory, Path.GetFileName(check.LogPath)), overwrite: true);
        await HarnessFiles.Publish(Path.Combine(directory, "bundle.json"), request.Bundle, ct);
        await HarnessFiles.Publish(Path.Combine(directory, "acceptance.json"), request, ct);
        await HarnessFiles.Publish(Path.Combine(directory, "evaluation-journal.json"), request.EvaluationJournal, ct);
        var body = $"# Harness change: {request.CampaignId}\n\nBase commit: {request.PatchValidation.BaseCommit}\nPatch SHA-256: {request.PatchValidation.PatchHash}\nPackage SHA-256: {request.Extension.PackageHash}\n\nPatch checks: {request.PatchValidation.Checks.Count}; behavior result: {request.Evaluation.Outcome}.\nCampaign tasks: {request.Evaluation.TaskExecutions}; reported tokens: {request.Evaluation.KnownTokens}.\n\nApply patch-candidate.diff to the pinned base and rerun commands in patch-plan.json.\nLoad the package through a host-authorized execution adapter and bind bundle.json as a unit.\nSee acceptance.json for evaluation identity; preserve the prior active bundle for rollback.\n\nThis is a local PR draft, not a created, merged or published remote PR.\n";
        await File.WriteAllTextAsync(Path.Combine(directory, "pull-request.md"), body, ct);
        var receipt = new HarnessDeliveryReceipt("LocalPackageAndPullRequestDraft", directory, request.Extension.PackageHash);
        await HarnessFiles.Publish(Path.Combine(directory, "delivery.json"), receipt, ct); return receipt;
    }
}
