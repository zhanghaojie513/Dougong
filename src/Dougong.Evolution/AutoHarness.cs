using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution;

public sealed record AutoHarnessResult(HarnessEvolutionResult Evaluation, IReadOnlyList<HarnessPlanningRecord> Planning,
    string? Package, string? PackageHash, HarnessBundleActivation? Activation);

/// <summary>Run development diagnosis, policy synthesis, independent validation and verified local delivery.</summary>
public sealed class AutoHarness(HarnessBundleStore store, IChatClient optimizer, IHarnessBundleEvaluator evaluator,
    Func<UsageDetails,HarnessResourceUsage> meter, string deliveryDirectory)
{
    /// <summary>Use repository replay as the evaluator for the normal optimization and delivery path.
    /// The host supplies isolated execution and generation, without scoring the change.</summary>
    public static AutoHarness ForRepository(HarnessBundleStore store, IChatClient optimizer,
        IRepositorySandbox sandbox, Func<UsageDetails,HarnessResourceUsage> meter,
        string deliveryDirectory, string currency = "USD") =>
        new(store, optimizer, new RepositoryEvidenceEvaluator(sandbox, currency), meter, deliveryDirectory);

    internal HarnessBundleStore Store => store;
    internal static string ActivationReason(string claim) => "Validated monitor campaign " + claim;

    public Task<AutoHarnessResult> OptimizeAsync(HarnessEvolutionPlan plan,
        IReadOnlyList<string>? exportableTools=null,CancellationToken ct=default)
        => OptimizeAtRevisionAsync(plan,exportableTools,null,null,ct);

    internal async Task<AutoHarnessResult> OptimizeAtRevisionAsync(HarnessEvolutionPlan plan,
        IReadOnlyList<string>? exportableTools,HarnessBundleActivation? expected,string? claim,CancellationToken ct)
    {
        var initial=await store.GetActiveAsync(plan.BundleName,ct) ?? throw new InvalidOperationException("No active bundle.");
        if (expected!=null && expected!=initial) throw new InvalidOperationException("Active revision changed.");
        var original=await store.ReadAsync(initial.Version,ct);
        if (original.Assets.Any(a=>a.Kind==HarnessAssetKind.ExecutionExtension))
            throw new InvalidOperationException("Use ExecutableHarnessCampaign for externally packaged binaries.");
        var history=new List<HarnessPlanningRecord>();
        var planner=new AutonomousHarnessPlanner(optimizer,meter,plan.Currency,exportableTools?.ToArray()??[],history.Add);
        var engine=new HarnessEvolutionEngine(store,planner,evaluator);
        var result=await engine.RunAsync(plan with { Promotion=HarnessPromotionMode.CandidateOnly },ct);
        var dir=Path.Combine(Path.GetFullPath(deliveryDirectory),result.RunId);
        Directory.CreateDirectory(dir);
        await HarnessFiles.Publish(Path.Combine(dir,"diagnosis.json"),history,ct);
        if (result.Outcome!=HarnessEvolutionOutcome.ValidatedCandidate || result.Candidate is not { } version)
            return new(result,history,null,null,null);
        var journal=await store.ReadRunJournalAsync(result.RunId,ct);
        if (result.Original!=initial.Version || journal.GetProperty("result").Deserialize<HarnessEvolutionResult>(HarnessBundleRules.Json)!=result)
            throw new InvalidDataException("Evaluation changed before delivery.");
        var bundle=await store.ReadAsync(version,ct);
        var path=Path.Combine(dir,"harness.zip");
        var temp=path+".tmp";
        try
        {
            using (var zip=ZipFile.Open(temp,ZipArchiveMode.Create))
            {
                void Write(string name,object value)
                {
                    using var entry=zip.CreateEntry(name).Open();
                    JsonSerializer.Serialize(entry,value,HarnessBundleRules.Json);
                }
                Write("bundle.json",bundle);
                Write("evaluation.json",result);
                Write("manifest.json",new { version,original=initial.Version,runId=result.RunId });
            }
            using (var zip=ZipFile.OpenRead(temp))
            {
                using var entry=zip.GetEntry("bundle.json")!.Open();
                if (await store.ImportAsync(JsonSerializer.Deserialize<HarnessBundle>(entry,HarnessBundleRules.Json)!,ct)!=version)
                    throw new InvalidDataException("Package round-trip mismatch.");
            }
            File.Move(temp,path);
        }
        finally { File.Delete(temp); }
        var hash=HarnessFiles.Hash(await File.ReadAllBytesAsync(path,ct));
        await HarnessFiles.Publish(Path.Combine(dir,"receipt.json"),new { version,hash,result.RunId },ct);
        HarnessBundleActivation? activation=null;
        if (plan.Promotion==HarnessPromotionMode.Automatic)
        {
            try { activation=await store.ActivateAsync(version,initial.Revision,claim==null ? "Validated package "+hash : ActivationReason(claim),ct); }
            catch(InvalidOperationException) when (!ct.IsCancellationRequested)
            {
                if ((await store.GetActiveAsync(plan.BundleName,ct))?.Revision==initial.Revision) throw;
                return new(result with {Outcome=HarnessEvolutionOutcome.ActivationConflict,Reason="Active revision changed after validation."},history,path,hash,null);
            }
        }
        return new(result,history,path,hash,activation);
    }
}
