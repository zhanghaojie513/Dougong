using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution;

/// <summary>One observed successful edit. Only use pinned, trusted development snapshots.</summary>
public sealed record RepositoryExample(string Commit,string Before,string After);

/// <summary>One contiguous change with matching context, induced without problem-specific rules.</summary>
public sealed record RepositoryRewrite(string Commit,string Before,string After)
{
    public static RepositoryRewrite? Learn(RepositoryExample example)
    {
        SdkPatchRules.Commit(example.Commit);
        var a=example.Before;
        var b=example.After;
        if(a is not {Length:>0 and <=65536} || b is not {Length:>0 and <=65536} || a==b)return null;
        int left=0,right=0,n=Math.Min(a.Length,b.Length);
        while(left<n && a[left]==b[left])left++;
        while(left+right<n && a[^(right+1)]==b[^(right+1)])right++;
        left=Math.Max(0,left-12);
        right=Math.Max(0,right-12);
        if(left>0 && char.IsLowSurrogate(a[left]))left--;
        if(right>0 && char.IsHighSurrogate(a[^(right+1)]))right--;
        var rule=new RepositoryRewrite(example.Commit,a[left..^right],b[left..^right]);
        return rule.Apply(a)==b ? rule : null;
    }

    public string? Apply(string text)
    {
        if(Before is not {Length:>=8 and <=2048} || After is not {Length:<=2048} || Before==After)return null;
        int at=text.IndexOf(Before,StringComparison.Ordinal);
        if(at<0 || text.IndexOf(Before,at+1,StringComparison.Ordinal)>=0)return null;
        return string.Concat(text.AsSpan(0,at),After,text.AsSpan(at+Before.Length));
    }
}

/// <summary>Host-attested paired calibration. Charge the full learning and verification budget in Cost.
/// Family must group forks. Repeats for a family use the same problem.</summary>
public sealed record RepositoryCalibration(string PolicyDigest,string Problem,RepositoryTransferPair Pair);

/// <summary>Optional local selector. A text policy needs independent transfer wins, no regressions,
/// improved cost per success, and a similar held-out win. No model is called to select it.</summary>
public static class RepositoryApplicability
{
    private static HashSet<string> Terms(string text)=>Regex.Matches(text.ToLowerInvariant(),@"[\p{L}\p{Nd}]+")
        .Select(m=>m.Value).Where(s=>s.Length>=3).ToHashSet(StringComparer.Ordinal);

    public static bool Allows(RepositoryPolicy policy,string problem,string family,
        IReadOnlyCollection<string> development,IReadOnlyList<RepositoryCalibration> calibration,int comparisons)
    {
        policy.Validate();
        if(string.IsNullOrWhiteSpace(family) || family.Trim()!=family || development.Count==0 ||
           development.Any(d=>string.IsNullOrWhiteSpace(d) || d.Trim()!=d) ||
           development.Contains(family,StringComparer.OrdinalIgnoreCase) ||
           calibration.Count is <2 or >4096 || problem is not {Length:>0 and <=4096})return false;
        var key=policy.Digest();
        if(calibration.Any(c=>c==null || c.PolicyDigest!=key || c.Problem is not {Length:>0 and <=4096}
           || c.Pair==null || string.Equals(c.Pair.Repository,family,StringComparison.OrdinalIgnoreCase)))return false;
        var decision=RepositoryTransferGate.Compare(calibration.Select(c=>c.Pair),development,comparisons);
        if(!decision.Eligible)return false;
        var target=Terms(problem);
        var supports=new List<double>();
        double nearestTie=0;
        foreach(var group in calibration.GroupBy(c=>c.Pair.Repository,StringComparer.OrdinalIgnoreCase))
        {
            if(group.Select(c=>c.Problem).Distinct().Count()!=1)return false;
            var terms=Terms(group.First().Problem);
            int common=target.Count(terms.Contains);
            if(common<2)continue;
            double similarity=(double)common/(terms.Count+target.Count-common);
            if(group.Any(c=>c.Pair.CandidatePassed && !c.Pair.BaselinePassed))supports.Add(similarity);
            else nearestTie=Math.Max(nearestTie,similarity);
        }
        return supports.Count(s=>s>=0.25 && s>nearestTie)>=2;
    }
}

/// <summary>Explicitly opted-in host policy for one independent run. No automatic activation.</summary>
public sealed record RepositorySelection(string Family,string[] DevelopmentFamilies,RepositoryExample[] Examples,
    RepositoryCalibration[] Calibration,int Comparisons,int MaxAdviceBytes);

public sealed record RepositorySelectionResult(string Route,RepositoryRepairRun Run,SdkPatchValidationResult? Local);

public sealed partial class RepositoryRepair
{
    internal static bool Independent(SdkPatchValidationPlan plan)
    {
        var checks=plan.Checks;
        return checks.Count>=3 && checks.Count(c=>c.BaselineExpectedExitCode!=0)>=2 &&
            checks.Any(c=>c.BaselineExpectedExitCode==0) &&
            checks.All(c=>c.CandidateExpectedExitCode==0 && Path.IsPathFullyQualified(c.Executable)) &&
            checks.Select(c=>JsonSerializer.Serialize(new {c.Executable,c.Arguments})).Distinct().Count()==checks.Count &&
            checks.Select(c=>c.Name).Distinct().Count()==checks.Count;
    }

    /// <summary>Try at most one unambiguous local patch before one model dispatch. Checks must include
    /// two distinct failing probes and a passing control. The host vouches for semantic independence,
    /// calibration authenticity, isolation and source families. Model prompts never receive check logs.</summary>
    public async Task<RepositorySelectionResult> RunSelectiveAsync(string id,string root,IChatClient model,
        Func<UsageDetails,HarnessResourceUsage> meter,RepositorySelection selection,CancellationToken ct=default)
    {
        var task=batch.Tasks.Single(t=>t.Id==id);
        if(!task.SymptomOnly || batch.Experience.Length!=0 || !Independent(task.Plan) ||
            selection.Examples is not {Length:<=64} || selection.Calibration is not {Length:<=4096} ||
            selection.DevelopmentFamilies is not {Length:>0 and <=128} ||
            selection.DevelopmentFamilies.Any(s=>string.IsNullOrWhiteSpace(s) || s!=s.Trim()) ||
            string.IsNullOrWhiteSpace(selection.Family) || selection.Family!=selection.Family.Trim() ||
            selection.DevelopmentFamilies.Contains(selection.Family,StringComparer.OrdinalIgnoreCase) ||
            selection.Examples.Any(x=>x==null || string.Equals(x.Commit,task.Plan.BaseCommit,StringComparison.OrdinalIgnoreCase)) ||
            selection.Comparisons is <1 or >1024 || selection.MaxAdviceBytes<0)
            throw new InvalidDataException("Independent selection requires a disjoint, protected symptom task.");
        var rules=selection.Examples.Select(RepositoryRewrite.Learn).OfType<RepositoryRewrite>().ToArray();
        var allow=batch.Policy is {} p && Encoding.UTF8.GetByteCount(p.Render())<=selection.MaxAdviceBytes &&
            RepositoryApplicability.Allows(p,task.Problem,selection.Family,selection.DevelopmentFamilies,
                selection.Calibration,selection.Comparisons);
        var dir=Directory.CreateDirectory(Path.Combine(root,Digest,id,"selection")).FullName;
        await using var claim=File.Open(Path.Combine(dir,"started"),FileMode.CreateNew);
        await HarnessFiles.Publish(Path.Combine(dir,"intent.json"),new {id,Digest,allow,
            selectionHash=HarnessFiles.Hash(JsonSerializer.SerializeToUtf8Bytes(selection))},ct);
        SdkPatchValidationResult? local=null;
        async Task<RepositorySelectionResult> Finish(string route,RepositoryRepairRun run)
        {
            var result=new RepositorySelectionResult(route,run,local);
            await HarnessFiles.Publish(Path.Combine(dir,"decision.json"),result,CancellationToken.None);
            return result;
        }
        if(rules.Length>0)
        {
            var timer=System.Diagnostics.Stopwatch.StartNew();
            var validator=new SdkPatchValidator(dir);
            var (sites,_,direct,_)=await ResolveSites(task,validator,ct);
            var source=await validator.CaptureSitesAsync(task.Plan.Repository,task.Plan.BaseCommit,sites,ct);
            var boundary=RepositoryEditBoundary.Resolve(task.Problem,sites,source.Files,task.Plan.AllowedDeclarations);
            var plan=SdkPatchValidator.Freeze(task.Plan with {
                AllowedFiles=sites.Select(s=>s.Path).Distinct().ToArray(),AllowedDeclarations=boundary.Allowed});
            RepositoryProtection.Verify(plan,RepositoryProtection.Required(sites,direct,boundary));
            var proposals=new Dictionary<(string Path,string Text),string>();
            foreach(var rule in rules)
            foreach(var (path,text) in source.Files)
            {
                ct.ThrowIfCancellationRequested();
                if(rule.Apply(text) is {} replacement)proposals.TryAdd((path,replacement),rule.Commit);
                if(proposals.Count>1)break;
            }
            if(proposals.Count==1)
            {
                var (edit,origin)=proposals.Single();
                string? patch=null;
                try { patch=HarnessSourceEdits.CreatePatch(source,[new(edit.Path,edit.Text)],true); }
                catch(InvalidDataException) { /* unsupported edit falls back to model */ }
                if(patch!=null)
                {
                    local=await validator.ValidateAsync(plan,patch,ct);
                    if(local.Outcome==SdkPatchValidationOutcome.ReviewReady && local.ImprovementObserved)
                        return await Finish("local",new(id,true,[origin],[],(decimal)timer.Elapsed.TotalSeconds,local));
                    if(local.Outcome!=SdkPatchValidationOutcome.Rejected || local.Checks.Any(c=>c.TimedOut))
                        return await Finish("abstain",new(id,false,[],[],(decimal)timer.Elapsed.TotalSeconds,local));
                }
            }
        }
        ct.ThrowIfCancellationRequested();
        var generated=await RunAsync(id,allow,root,model,meter,ct,firstOnly:true,coordinated:true);
        return await Finish(allow?"policy":"direct",generated);
    }
}
