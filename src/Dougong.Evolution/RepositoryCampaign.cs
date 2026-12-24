using System.Text.Json;

namespace Dougong.Evolution;

/// <summary>Adapter for host-verified paired repository runs. Activation selects a repair policy, never a source patch.</summary>
public sealed class RepositoryCampaign : IHarnessBundleEvaluator, IHarnessBundleOptimizer
{
    private readonly string digest;
    private readonly bool comparePreflight;
    private readonly bool binding;
    private readonly bool scoped;
    private readonly bool pairedBoundary;
    private readonly bool pairedFlow, coordinated;
    private readonly Func<string,bool,RepositoryRepairRun> load;
    private readonly Func<RepositoryRepairRun,bool[]> behavior;
    public RepositoryCampaign(string manifestSha256,Func<string,bool,RepositoryRepairRun> load,
        Func<RepositoryRepairRun,bool[]> behavior,bool comparePreflight=false,bool binding=false,bool scoped=false,bool pairedBoundary=false,bool pairedFlow=false,bool coordinated=false)
    {
        if (manifestSha256.Length!=64 || !manifestSha256.All(char.IsAsciiHexDigit)) throw new ArgumentException("Invalid manifest digest.");
        if(pairedFlow && pairedBoundary || (pairedBoundary || pairedFlow) && !(comparePreflight && binding && scoped))throw new ArgumentException("Require scoped control.");
        if(coordinated && (pairedFlow || pairedBoundary || scoped || binding || comparePreflight))throw new ArgumentException("Independent coordination only.");
        this.coordinated=coordinated;
        this.pairedFlow=pairedFlow;
        this.pairedBoundary=pairedBoundary;
        this.binding=binding;
        this.scoped=scoped;
        this.comparePreflight=comparePreflight;
        digest=manifestSha256;
        this.load=load;
        this.behavior=behavior;
    }
    public HarnessBundle Policy(bool reuse) => new("repository-repair",[
        new(HarnessAssetKind.SystemPrompt,"repository",coordinated ? JsonSerializer.Serialize(new {manifest=digest,reuse,firstOnly=true,coordinated=true}) : pairedFlow ? JsonSerializer.Serialize(new {manifest=digest,reuse=true,preflight=true,binding=true,scoped=true,firstOnly=true,flow=reuse}) : pairedBoundary ? JsonSerializer.Serialize(new {manifest=digest,reuse=true,preflight=true,binding=true,scoped=true,firstOnly=true,boundary=reuse}) : scoped ? JsonSerializer.Serialize(new {manifest=digest,reuse=true,preflight=true,binding=true,scoped=reuse}) : comparePreflight ? JsonSerializer.Serialize(new {manifest=digest,reuse=true,preflight=reuse,binding=binding && reuse}) : JsonSerializer.Serialize(new {manifest=digest,reuse})),
        new(HarnessAssetKind.ContextPolicy,"context",JsonSerializer.Serialize(new HarnessContextPolicy(32768,8192))),
        new(HarnessAssetKind.ToolPolicy,"tools",JsonSerializer.Serialize(new HarnessToolPolicy([]))),
        new(HarnessAssetKind.CompletionCheck,"completion",JsonSerializer.Serialize(new HarnessCompletionPolicy(["behavior"]))) ]);

    public static bool UsesHistory(HarnessBundle bundle,string expectedDigest) => ReadPolicy(bundle,expectedDigest).Reuse;
    public static (bool Reuse,bool Preflight) ReadPolicy(HarnessBundle bundle,string expectedDigest)
    {
        var settings=ReadSettings(bundle,expectedDigest);
        return (settings.Reuse,settings.Preflight);
    }
    public static (bool Reuse,bool Preflight,bool Binding) ReadSettings(HarnessBundle bundle,string expectedDigest)
    {
        var policy=JsonSerializer.Deserialize<JsonElement>(bundle.Assets.Single(a=>a.Kind==HarnessAssetKind.SystemPrompt && a.Target=="repository").Content);
        if(policy.GetProperty("manifest").GetString()!=expectedDigest) throw new InvalidDataException("Repository policy drift.");
        return (policy.GetProperty("reuse").GetBoolean(),policy.TryGetProperty("preflight",out var enabled) && enabled.GetBoolean(),policy.TryGetProperty("binding",out var b) && b.GetBoolean());
    }
    public static bool UsesScope(HarnessBundle bundle,string digest)
    {
        var settings=ReadSettings(bundle,digest);
        var policy=JsonSerializer.Deserialize<JsonElement>(bundle.Assets.Single(a=>a.Kind==HarnessAssetKind.SystemPrompt && a.Target=="repository").Content);
        var enabled=policy.TryGetProperty("scoped",out var s) && s.GetBoolean();
        if(enabled && settings!=(true,true,true))throw new InvalidDataException("Incomplete scope policy.");
        return enabled;
    }
    public static (bool FirstOnly,bool Boundary) ReadSubmission(HarnessBundle bundle,string digest)
    {
        var scoped=UsesScope(bundle,digest);
        var policy=JsonSerializer.Deserialize<JsonElement>(bundle.Assets.Single(a=>a.Kind==HarnessAssetKind.SystemPrompt && a.Target=="repository").Content);
        var first=policy.TryGetProperty("firstOnly",out var f) && f.GetBoolean();
        var boundary=policy.TryGetProperty("boundary",out var b) && b.GetBoolean();
        if(boundary && !(first && scoped))throw new InvalidDataException("Incomplete boundary policy.");
        return (first,boundary);
    }
    public static bool UsesCoordination(HarnessBundle bundle,string digest)
    {
        var policy=JsonSerializer.Deserialize<JsonElement>(bundle.Assets.Single(a=>a.Kind==HarnessAssetKind.SystemPrompt && a.Target=="repository").Content);
        var enabled=policy.TryGetProperty("coordinated",out var flag) && flag.GetBoolean();
        var (_,normalize,bind)=ReadSettings(bundle,digest);
        if(enabled && (normalize || bind || UsesScope(bundle,digest) || UsesFlow(bundle,digest) || ReadSubmission(bundle,digest)!=(true,false)))
            throw new InvalidDataException("Invalid coordinated policy.");
        return enabled;
    }
    public static bool UsesFlow(HarnessBundle bundle,string digest)
    {
        var flags=ReadSubmission(bundle,digest);
        var policy=JsonSerializer.Deserialize<JsonElement>(bundle.Assets.Single(a=>a.Kind==HarnessAssetKind.SystemPrompt && a.Target=="repository").Content);
        var enabled=policy.TryGetProperty("flow",out var f) && f.GetBoolean();
        if(enabled && (flags!=(true,false) || !UsesScope(bundle,digest)))throw new InvalidDataException("Invalid flow policy.");
        return enabled;
    }
    public Task<HarnessOptimizationProposal> ProposeAsync(HarnessOptimizationRequest request,CancellationToken ct)
        => Task.FromResult(new HarnessOptimizationProposal(Policy(true),coordinated?"Retrieve witnessed edits for the same group insertion interface.":pairedFlow?"Use a single flow operation across language runtimes.":pairedBoundary?"Use shared typed input contracts on the first submission.":comparePreflight?"Normalize bounded submissions and align supported edits before checking the same historical policy.":"Project witnessed presence guards before model dispatch and check duplicate edits.",
            request.Observations.Select(o=>o.TaskId).ToArray(),new(0,null,"PLAN")));

    public Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest request,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var (reuse,preflight)=ReadPolicy(request.Bundle,digest);
        if(comparePreflight && !reuse || !comparePreflight && preflight)throw new InvalidDataException("Unexpected control policy.");
        var submission=ReadSubmission(request.Bundle,digest);
        if((pairedBoundary || pairedFlow) && !submission.FirstOnly)throw new InvalidDataException("First submission required.");
        if(coordinated!=UsesCoordination(request.Bundle,digest))throw new InvalidDataException("Unexpected coordination policy.");
        var run=load(request.Task.Id,pairedFlow?UsesFlow(request.Bundle,digest):pairedBoundary?submission.Boundary:scoped?UsesScope(request.Bundle,digest):comparePreflight?preflight:reuse);
        var v=run.Validation;
        var bits=behavior(run);
        var passed=bits.All(x=>x);
        if(run.Id!=request.Task.Id || run.Reuse!=reuse || coordinated && (run.Bills.Length!=1 || !reuse && run.Lessons.Length!=0) || (pairedBoundary || pairedFlow) && run.Bills.Length!=1 || run.Bills.Length>3 || run.Bills.Any(b=>b<=0) ||
           run.Bills.Length==0 && (!reuse || run.Lessons.Length==0) || run.Seconds is <=0 or >420 ||
           bits.Length is <2 or >128 || v.Checks.Count!=2 || v.Checks.Any(c=>c.TimedOut) ||
           v.Outcome is not (SdkPatchValidationOutcome.ReviewReady or SdkPatchValidationOutcome.Rejected) ||
           passed!=(v.Outcome==SdkPatchValidationOutcome.ReviewReady) || passed!=v.ImprovementObserved)
            throw new InvalidDataException("Incomplete or inconsistent repository evidence.");
        return Task.FromResult(new HarnessTaskEvaluation(true,passed,[new("behavior",passed,v.PatchHash)],
            new(passed?1:0,run.Seconds,new(run.Bills.Sum(),null,"PLAN")),v.Reason,v.Id)
        {
            ProbePasses=string.Concat(bits.Select(x=>x?'1':'0')),
            ExecutionEvidence=JsonSerializer.SerializeToElement(new {openVerifier=true,v.PatchHash,v.BaseCommit,run.Lessons})
        });
    }
}
