using System.Text;

namespace Dougong.Evolution;

/// <summary>Domain-independent exploration of text arguments. Hosts provide a trusted reference
/// (or an independent contract) and isolated observations of the original implementation.</summary>
public static class RepositoryProbeGenerator
{
    /// <summary>Mutate only public seeds. Never evaluate held-out arguments. Null rejects an unsupported
    /// argument. A changing result on replay invalidates the observation batch.</summary>
    public static async Task<RepositoryProbe[]> ExpandAsync(
        IReadOnlyList<string> publicSeeds,IReadOnlyList<string> excluded,int budget,
        Func<string,CancellationToken,Task<string?>> original,
        Func<string,CancellationToken,Task<string?>> reference,CancellationToken ct=default)
    {
        if(publicSeeds.Count is <1 or >32 || excluded.Count>4096 || budget is <1 or >512)
            throw new ArgumentOutOfRangeException(nameof(budget));
        var seen=new HashSet<string>(StringComparer.Ordinal);
        var utf8=new UTF8Encoding(false,true);
        foreach(var x in excluded.Concat(publicSeeds))
        {
            if(x==null || x.Length>4096 || !seen.Add(x))throw new InvalidDataException("Invalid or overlapping seeds.");
            _=utf8.GetByteCount(x);
        }
        var seeds=publicSeeds.ToArray();
        IEnumerable<string> Explore()
        {
            // Interleave seeds and distribute changes across the entire string.
            var offsets=seeds.Select(s=>s.EnumerateRunes().Select(r=>r.Utf16SequenceLength)
                .Aggregate(new List<int>{0},(list,width)=>{list.Add(list[^1]+width);return list;})).ToArray();
            foreach(var a in seeds)yield return a+a;
            for(int step=0;step<budget;step++)
            {
                for(int i=0;i<seeds.Length;i++)
                {
                    var cuts=offsets[i];
                    int length=cuts.Count-1;
                    if(step>=length)continue;
                    int index=step*length/Math.Min(budget,length);
                    int start=cuts[index],end=cuts[index+1];
                    var s=seeds[i];
                    yield return s.Remove(start,end-start);
                    yield return s.Insert(start,s[start..end]);
                    yield return s[..start]+seeds[(i+1)%seeds.Length];
                }
            }
        }
        var output=new List<RepositoryProbe>();
        foreach(var input in Explore().Where(x=>x.Length<=4096 && seen.Add(x)).Take(budget))
        {
            ct.ThrowIfCancellationRequested();
            var expected=await reference(input,ct);
            if(expected==null)continue;
            var before=await original(input,ct);
            if(before==null)continue;
            if(expected.Length>8192 || before.Length>8192 ||
               expected!=await reference(input,ct) || before!=await original(input,ct))
                throw new InvalidDataException("Oversized or unstable observation.");
            output.Add(new(input,before,expected));
        }
        return output.ToArray();
    }
}
