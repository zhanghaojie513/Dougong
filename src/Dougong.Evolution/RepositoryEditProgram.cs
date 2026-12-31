using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dougong.Evolution;

/// <summary>Only public probe outcomes and edit geometry may enter a repair program.</summary>
public sealed record RepositoryEditOption(string Form,int Repro,int Control,int Hunks,int Lines,int Bytes,int Order);

/// <summary>Bounded edit-space search. A host supplies originals, single-hunk removals
/// and disjoint combinations. Never invoke commands or evaluate planner-supplied code.</summary>
public sealed class RepositoryEditProgram
{
    private static readonly JsonSerializerOptions Strict=new()
    {
        AllowDuplicateProperties=false,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow
    };
    private sealed record Spec(string[] forms,string[] rank);
    private static readonly string[] Fields=["repro","control","both","hunks","lines","bytes","order"];
    private readonly Spec spec;
    public string Digest {get;}

    public RepositoryEditProgram(string program)
    {
        if(program.Length is 0 or >2048)throw new InvalidDataException("Invalid program length.");
        spec=JsonSerializer.Deserialize<Spec>(program,Strict)??throw new InvalidDataException();
        if(spec.forms is not {Length:>=1 and <=3} || !spec.forms.Contains("original") ||
            spec.forms.Distinct().Count()!=spec.forms.Length ||
            spec.forms.Any(f=>f is not ("original" or "drop" or "merge")) ||
            spec.rank is not {Length:>=1 and <=7} ||
            spec.rank.Any(k=>k is not {Length:>=2} || k[0] is not ('+' or '-') || !Fields.Contains(k[1..])) ||
            spec.rank.Select(k=>k[1..]).Distinct().Count()!=spec.rank.Length)
            throw new InvalidDataException("Invalid search program.");
        Digest=HarnessFiles.Hash(JsonSerializer.SerializeToUtf8Bytes(spec));
    }

    public int Choose(IReadOnlyList<RepositoryEditOption> options)
    {
        if(options.Count is <1 or >32)throw new InvalidDataException("Invalid search space.");
        int best=-1;
        for(int i=0;i<options.Count;i++)
        {
            var row=options[i];
            if(row.Form is not ("original" or "drop" or "merge") || row.Repro is <0 or >1 ||
                row.Control is <0 or >1 || row.Hunks is <1 or >16 || row.Lines is <1 or >512 ||
                row.Bytes is <0 or >65536 || row.Order!=i)
                throw new InvalidDataException("Invalid option.");
            if(!spec.forms.Contains(row.Form))continue;
            if(best<0){best=i;continue;}
            foreach(var key in spec.rank)
            {
                int Value(RepositoryEditOption x)=>key[1..] switch
                {
                    "repro"=>x.Repro,"control"=>x.Control,"both"=>x.Repro*x.Control,
                    "hunks"=>x.Hunks,"lines"=>x.Lines,"bytes"=>x.Bytes,"order"=>x.Order,
                    _=>throw new InvalidOperationException()
                };
                int delta=Value(row)-Value(options[best]);
                if(delta==0)continue;
                if(key[0]=='+'?delta>0:delta<0)best=i;
                break;
            }
        }
        return best;
    }

    /// <summary>Compare matched executions. Report the effect of a removal only on
    /// checks that ran in both arms. No inference from timeouts or missing evidence.</summary>
    public static int[] RemovalEffect(bool[] full,bool[] without)
    {
        if(full.Length is <1 or >256 || full.Length!=without.Length)throw new InvalidDataException();
        return full.Zip(without,(x,y)=>(y?1:0)-(x?1:0)).ToArray();
    }
}
