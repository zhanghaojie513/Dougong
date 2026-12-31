using System.Text.Json;

namespace Dougong.Evolution;

/// <summary>Canonical host observations. Include exceptions and post-call state when relevant.
/// Expected must come from an independent specification or trusted reference.</summary>
public sealed record RepositoryProbe(string Input,string Original,string Expected);

public enum RepositoryMismatch { Regression, Unfixed, Divergent }

public sealed record RepositoryCounterexample(RepositoryMismatch Kind,RepositoryProbe Probe,string Actual);

/// <summary>Only feedback-set observations are disclosed to the synthesizer.</summary>
public sealed record RepositoryRevision(int Round,string? Previous,string? Rejection,
    IReadOnlyList<RepositoryCounterexample> Witnesses);

public sealed record RepositoryRevisionReceipt(string OperatorHash,string? PatchHash,string? Rejection,
    int Regressions,int Unfixed,int Divergent,string EvidenceHash);

public sealed record RepositorySearchResult(string? VerifiedPatch,IReadOnlyList<RepositoryRevisionReceipt> Attempts);

/// <summary>Bounded counterexample-guided synthesis. All callbacks run in the host's trust domain.
/// The host must isolate operator application and code execution. No candidate is auto-activated.</summary>
public static class RepositoryCounterexamples
{
    public static RepositoryMismatch? Classify(RepositoryProbe probe,string actual)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(actual);
        if(probe.Expected==actual)return null;
        if(probe.Original==probe.Expected)return RepositoryMismatch.Regression;
        return actual==probe.Original?RepositoryMismatch.Unfixed:RepositoryMismatch.Divergent;
    }

    // Holdout validation is terminal, even when it fails. Never adapt to a private failure.
    public static async Task<RepositorySearchResult> SearchAsync(
        IReadOnlyList<RepositoryProbe> feedback,IReadOnlyList<RepositoryProbe> holdout,int budget,
        Func<RepositoryRevision,CancellationToken,Task<string>> synthesize,
        Func<string,CancellationToken,Task<string?>> applyToOriginal,
        Func<string,string,CancellationToken,Task<string?>> observe,CancellationToken ct=default)
    {
        if(budget is <1 or >8)throw new ArgumentOutOfRangeException(nameof(budget));
        var inputs=new HashSet<string>(StringComparer.Ordinal);
        RepositoryProbe[] Freeze(IReadOnlyList<RepositoryProbe> probes)
        {
            if(probes.Count is <2 or >512)throw new InvalidDataException("Invalid probe count.");
            var rows=probes.ToArray();
            foreach(var row in rows)
                if(row is not {Input.Length:<=4096,Original.Length:<=8192,Expected.Length:<=8192} ||
                    !inputs.Add(row.Input))throw new InvalidDataException("Missing or overlapping evidence.");
            if(!rows.Any(p=>p.Original==p.Expected) || !rows.Any(p=>p.Original!=p.Expected))
                throw new InvalidDataException("Each partition requires a control and a failure.");
            return rows;
        }
        var visible=Freeze(feedback);
        var blind=Freeze(holdout);
        var receipts=new List<RepositoryRevisionReceipt>();
        var request=new RepositoryRevision(1,null,null,[]);
        var seen=new HashSet<string>(StringComparer.Ordinal);
        for(int round=1;round<=budget;round++)
        {
            ct.ThrowIfCancellationRequested();
            var program=await synthesize(request,ct);
            if(string.IsNullOrWhiteSpace(program) || program.Length>16384)
                throw new InvalidDataException("Missing or oversized operator.");
            var digest=HarnessEditCatalog.Hash(program);
            var patch=seen.Add(digest)?await applyToOriginal(program,ct):null;
            string? reason=null;
            var differences=new List<RepositoryCounterexample>();
            var observations=new List<string>();
            async Task Measure(RepositoryProbe[] rows)
            {
                foreach(var probe in rows)
                {
                    ct.ThrowIfCancellationRequested();
                    var actual=await observe(patch!,probe.Input,ct);
                    if(actual is not {Length:<=8192})
                        throw new InvalidDataException("Incomplete execution cannot establish a counterexample.");
                    observations.Add(actual);
                    if(Classify(probe,actual) is {} kind)differences.Add(new(kind,probe,actual));
                }
            }
            var terminal=false;
            if(string.IsNullOrWhiteSpace(patch) || patch.Length>262144)
            {
                reason="invalid or repeated operator";
                patch=null;
            }
            else
            {
                await Measure(visible);
                if(differences.Count>0)reason="counterexample";
                else
                {
                    terminal=true;
                    await Measure(blind);
                    if(differences.Count>0)reason="holdout rejected";
                }
            }
            int Count(RepositoryMismatch kind)=>differences.Count(d=>d.Kind==kind);
            var hash=HarnessFiles.Hash(JsonSerializer.SerializeToUtf8Bytes(new {visible,blind,observations}));
            receipts.Add(new(digest,patch==null?null:HarnessEditCatalog.Hash(patch),reason,
                Count(RepositoryMismatch.Regression),Count(RepositoryMismatch.Unfixed),Count(RepositoryMismatch.Divergent),hash));
            if(terminal)return new(reason==null?patch:null,receipts.ToArray());
            var witnesses=differences.GroupBy(d=>d.Kind)
                .Select(g=>g.OrderBy(d=>d.Probe.Input.Length).ThenBy(d=>d.Probe.Input,StringComparer.Ordinal).First()).ToArray();
            request=new(round+1,program,reason,witnesses);
        }
        return new(null,receipts.ToArray());
    }
}
