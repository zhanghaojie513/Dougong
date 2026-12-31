using System.Text.Json;

namespace Dougong.Evolution;

/// <summary>One model prediction per input from two contexts. Null is abstention.
/// Values are canonical serialized observations including exceptions and visible mutations.</summary>
public sealed record RepositoryPrediction(string Input,string Original,string? Documentation,string? Tests);

/// <summary>Provisional feedback only. Agreement between two calls is not independent validation.</summary>
public sealed class RepositoryHypotheses
{
    public IReadOnlyList<RepositoryProbe> Agreed {get;}
    public bool Usable {get;}
    public string Digest {get;}

    public RepositoryHypotheses(IEnumerable<RepositoryPrediction> predictions)
    {
        var rows=predictions.Take(513).ToArray();
        var seen=new HashSet<string>(StringComparer.Ordinal);
        if(rows.Length is <2 or >512 || rows.Any(p=>p is not {Input.Length:<=4096,Original.Length:<=8192}
            || p.Documentation is {Length:>8192} || p.Tests is {Length:>8192} || !seen.Add(p.Input)))
            throw new InvalidDataException("Missing, duplicate or oversized prediction.");
        Digest=HarnessFiles.Hash(JsonSerializer.SerializeToUtf8Bytes(rows));
        var claims=rows.Where(p=>p.Documentation is {Length:>0} && p.Documentation==p.Tests)
            .Select(p=>new RepositoryProbe(p.Input,p.Original,p.Tests!)).ToArray();
        Agreed=Array.AsReadOnly(claims);
        Usable=claims.Any(p=>p.Expected==p.Original) && claims.Any(p=>p.Expected!=p.Original);
    }

    public bool Matches(IReadOnlyDictionary<string,string> observations)=>
        Usable && Agreed.All(p=>observations.TryGetValue(p.Input,out var value) && p.Expected==value);
}

/// <summary>One pinned development task. ContractHash binds the harness and independent checks.
/// Model hypotheses alone cannot supply these checks. Costs are total host charges in the same unit.</summary>
public sealed record RepositoryReplayCase(string Repository,string BaseCommit,string ContractHash,
    HarnessCheckSnapshot Snapshot,long Cost);

/// <summary>Immutable per-task incumbents. The host verifies receipts, persists returned versions and
/// runs new-domain evaluation separately. No transfer to another commit, contract or task.</summary>
public sealed class RepositoryRetention
{
    public IReadOnlyDictionary<string,RepositoryReplayCase> Cases {get;}
    public string Digest {get;}

    public RepositoryRetention(IReadOnlyDictionary<string,RepositoryReplayCase> cases)
    {
        if(cases.Count>512)throw new InvalidDataException("Oversized replay set.");
        var copy=new SortedDictionary<string,RepositoryReplayCase>(StringComparer.Ordinal);
        foreach(var (id,c) in cases)
        {
            if(string.IsNullOrWhiteSpace(id) || c==null || string.IsNullOrWhiteSpace(c.Repository)
                || c.Cost<=0 || c.Snapshot==null || c.ContractHash is not {Length:64}
                || !c.ContractHash.All(char.IsAsciiHexDigit))
                throw new InvalidDataException("Incomplete replay evidence.");
            SdkPatchRules.Commit(c.BaseCommit);
            copy.Add(id,c);
        }
        Cases=new System.Collections.ObjectModel.ReadOnlyDictionary<string,RepositoryReplayCase>(copy);
        Digest=HarnessFiles.Hash(JsonSerializer.SerializeToUtf8Bytes(copy));
    }

    private static bool SameScope(RepositoryReplayCase a,RepositoryReplayCase b)=>
        a.Repository==b.Repository && a.BaseCommit==b.BaseCommit && a.ContractHash==b.ContractHash;

    /// <summary>Every incumbent must still run. An incompatible challenger affects only its own scope.
    /// Require all independent checks and no cost increase before replacing a successful incumbent.</summary>
    public async Task<RepositoryRetention> AdvanceAsync(
        IReadOnlyDictionary<string,RepositoryReplayCase> challengers,
        Func<string,RepositoryReplayCase,CancellationToken,Task<RepositoryReplayCase>> replay,
        CancellationToken ct=default)
    {
        var candidates=new RepositoryRetention(challengers);
        var next=new Dictionary<string,RepositoryReplayCase>(StringComparer.Ordinal);
        foreach(var (id,prior) in Cases)
        {
            ct.ThrowIfCancellationRequested();
            var current=await replay(id,prior,ct);
            if(current==null || !SameScope(prior,current) || prior.Snapshot.SourceHash!=current.Snapshot.SourceHash
                || prior.Snapshot.RegressionsIn(current.Snapshot).Count!=0 || current.Cost<=0
                || current.Snapshot.Checks.Any(c=>!c.Passed))
                throw new InvalidDataException("Incumbent replay failed or changed scope.");
            next.Add(id,current);
        }
        foreach(var (id,candidate) in candidates.Cases)
        {
            if(candidate.Snapshot.Checks.Any(c=>!c.Passed))continue;
            if(next.TryGetValue(id,out var old))
            {
                if(!SameScope(old,candidate))throw new InvalidDataException("Mismatched replay scope.");
                if(old.Snapshot.RegressionsIn(candidate.Snapshot).Count!=0 ||
                    candidate.Cost>=old.Cost || candidate.Cost>=Cases[id].Cost)continue;
            }
            next[id]=candidate;
        }
        return new RepositoryRetention(next);
    }
}

/// <summary>Matched runs on host-verified unseen repositories. Charge learning and all attempts
/// exactly once across the rows. A null charge means missing metering.</summary>
public sealed record RepositoryTransferPair(string Repository,int Repeat,bool BaselinePassed,bool CandidatePassed,
    decimal? BaselineCost,decimal? CandidateCost);

public sealed record RepositoryTransferDecision(int Wins,int Losses,int Ties,bool Complete,
    bool Sustained,bool Efficient,bool Eligible);

/// <summary>Conservative non-activation check for a candidate against one baseline.
/// Require a separate comparison for each preregistered baseline and account for multiplicity.</summary>
public static class RepositoryTransferGate
{
    public static RepositoryTransferDecision Compare(IEnumerable<RepositoryTransferPair> trials,
        IReadOnlyCollection<string> developmentRepositories,int comparisons)
    {
        if(comparisons is <1 or >1024)throw new ArgumentOutOfRangeException(nameof(comparisons));
        var rows=trials.Take(65537).ToArray();
        var development=developmentRepositories.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(rows.Length is <2 or >65536 || rows.Any(r=>r==null || string.IsNullOrWhiteSpace(r.Repository)
            || r.Repository!=r.Repository.Trim() || development.Contains(r.Repository) || r.Repeat<0))
            throw new InvalidDataException("Missing or reused transfer task.");
        var groups=rows.GroupBy(r=>r.Repository,StringComparer.OrdinalIgnoreCase).ToArray();
        int repeats=rows.Max(r=>r.Repeat)+1;
        if(repeats<2 || groups.Any(g=>g.Count()!=repeats || g.Select(r=>r.Repeat).Distinct().Count()!=repeats))
            throw new InvalidDataException("Incomplete paired rounds.");
        static int Delta(IEnumerable<RepositoryTransferPair> g)=>g.Count(r=>r.CandidatePassed)-g.Count(r=>r.BaselinePassed);
        int wins=groups.Count(g=>Delta(g)>0),losses=groups.Count(g=>Delta(g)<0);
        var complete=rows.All(r=>r.BaselineCost is >0 && r.CandidateCost is >0);
        bool sustained=rows.GroupBy(r=>r.Repeat).All(g=>Delta(g)>0);
        bool efficient=complete && rows.Count(r=>r.CandidatePassed)*rows.Sum(r=>r.BaselineCost!.Value)>
            rows.Count(r=>r.BaselinePassed)*rows.Sum(r=>r.CandidateCost!.Value);
        // With no losses the one-sided exact sign probability is 2^-wins.
        bool eligible=efficient && sustained && !rows.Any(r=>r.BaselinePassed && !r.CandidatePassed) &&
            Math.Pow(.5,wins)<=.05/comparisons;
        return new(wins,losses,groups.Length-wins-losses,complete,sustained,efficient,eligible);
    }
}
