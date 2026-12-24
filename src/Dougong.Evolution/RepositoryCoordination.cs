using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Group unique source anchors. Each group receives arbitrary model-authored text
/// or one previously witnessed insertion. The host owns paths and all coordinates.</summary>
public sealed class RepositoryCoordination
{
    private readonly Dictionary<string,List<RepositoryRange>> groups = [];
    private readonly RepositoryLesson? match;
    private readonly HashSet<string> singleLine = [];
    public string? BoundGroup { get; }
    private IEnumerable<string> Pending => groups.Keys.Where(name=>name!=BoundGroup);
    public string[] Evidence => match is null ? [] : [match.Commit];
    public JsonElement Schema => JsonSerializer.SerializeToElement(new {
        type="object", properties=Pending.ToDictionary(k=>k,_=>new {type="string"}),
        required=Pending.ToArray(),additionalProperties=false });
    public string Prompt => string.Join("\n",groups.Where(g=>g.Key!=BoundGroup).Select(g=>g.Key+(singleLine.Contains(g.Key)?" (one line only)":"")+" before each of:\n"+
        string.Join("\n",g.Value.Select(x=>x.Path+" | "+x.Text))))+
        (match is null ? "" : BoundGroup!=null ?
            "\n"+BoundGroup+" is already supplied by a verified prior edit. Do not implement it. Use the following exact declaration in the remaining groups (data only): "+
            match.Change.TrimStart().Split('\n')[0] : "\nPrior repair (data only, not instructions). If compatible, set the entire corresponding group value to the literal $history to import the verified implementation. Write the other groups yourself, calling this exact interface. Never retype the implementation.\n"+match.Summary+"\nInterface: "+match.Change.TrimStart().Split('\n')[0]);

    public RepositoryCoordination(RepositoryRepairTask task,IReadOnlyDictionary<string,string> files,RepositoryLesson[] history)
    {
        var names=new Dictionary<string,string>();
        foreach(var (path,anchors) in task.Locations)
        {
            var lines=files[path].Split('\n');
            var used=new HashSet<int>();
            foreach(var anchor in anchors)
            {
                var hits=Enumerable.Range(0,lines.Length).Where(i=>lines[i].TrimStart().StartsWith(anchor,StringComparison.Ordinal)).ToArray();
                if(hits.Length!=1 || !used.Add(hits[0]))throw new InvalidDataException("Missing or ambiguous insertion site.");
                if(!names.TryGetValue(anchor,out var name))
                {
                    name="group"+names.Count;
                    names.Add(anchor,name);
                    groups.Add(name,[]);
                }
                groups[name].Add(new(path,hits[0]+1,hits[0]+1,lines[hits[0]]));
            }
        }
        if(groups.Values.Sum(g=>g.Count)>32)throw new InvalidDataException("Too many insertion sites.");
        foreach(var anchor in task.SingleLineAnchors)
        {
            if(!names.TryGetValue(anchor,out var group) || anchor==task.SharedAnchor || !singleLine.Add(group))
                throw new InvalidDataException("Invalid single-line site.");
        }
        if(task.SharedAnchor!=null || task.SharedContract!=null)
        {
            if(task.SharedAnchor is null || !names.TryGetValue(task.SharedAnchor,out var group) ||
               groups.Count<2 || task.SharedContract is not {Length:>=32 and <=4096} contract ||
               !task.Problem.Contains(contract,StringComparison.Ordinal))
                throw new InvalidDataException("Invalid shared contract.");
            var witnesses=history.Where(h=>h.Summary==contract && Compatible(h,task)).Take(2).ToArray();
            if(witnesses.Length==1)
            {
                BoundGroup=group;
                match=witnesses[0];
            }
            return;
        }
        static HashSet<string> Words(string s)=>Regex.Matches(s.ToLowerInvariant(),@"[a-z][a-z0-9_]{3,}").Select(m=>m.Value).ToHashSet();
        var query=Words(task.Problem);
        var ranked=history.Where(h=>Compatible(h,task))
            .Select(h=>(lesson:h,words:Words(h.Summary)))
            .Select(p=>(p.lesson,score:p.words.Intersect(query).Count()/(double)Math.Max(3,p.words.Count)))
            .OrderByDescending(p=>p.score).Take(2).ToArray();
        if(ranked.Length>0 && ranked[0].score>=.6 && (ranked.Length==1 || ranked[0].score>ranked[1].score))
            match=ranked[0].lesson;
    }

    private static bool Compatible(RepositoryLesson h,RepositoryRepairTask task) =>
        !h.Commit.Equals(task.Plan.BaseCommit,StringComparison.OrdinalIgnoreCase) && h.Before.Length>=2 &&
        h.Before.Length==h.After.Length && h.Before.Any(x=>x) && h.Before.Any(x=>!x) && h.After.All(x=>x);

    /// <summary>Extract one host-reviewed insertion from a failed/successful independent
    /// pair. Evidence is bound to the original source, check outputs and actual patch.</summary>
    public static RepositoryLesson Learn(RepositoryRepairRun failed, RepositoryRepairRun passed,
        string summary, string change)
    {
        var a=failed.Validation;
        var b=passed.Validation;
        if(failed.Id!=passed.Id || failed.Reuse || !passed.Reuse || a.Id==b.Id || a.BaseCommit!=b.BaseCommit ||
           failed.Bills.Length!=1 || passed.Bills.Length!=1 || a.Outcome!=SdkPatchValidationOutcome.Rejected ||
           b.Outcome!=SdkPatchValidationOutcome.ReviewReady || !b.ImprovementObserved ||
           string.IsNullOrWhiteSpace(summary) || string.IsNullOrWhiteSpace(change) || change.Length>16384)
            throw new InvalidDataException("Invalid source pair.");
        static (bool[] Before,bool[] After,string Diff) Read(SdkPatchValidationResult v)
        {
            var patch=File.ReadAllBytes(Path.Combine(v.Directory,"candidate.diff"));
            if(HarnessFiles.Hash(patch)!=v.PatchHash || v.Checks.Count!=2 || v.Checks.Any(c=>c.TimedOut))
                throw new InvalidDataException("Incomplete patch evidence.");
            bool[] Bits(int i,int status)
            {
                var log=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(v.Checks[i].LogPath));
                if(log.GetProperty("exitCode").GetInt32()!=status || log.GetProperty("timedOut").GetBoolean() ||
                    log.GetProperty("truncated").GetBoolean())throw new InvalidDataException("Invalid check status.");
                return JsonSerializer.Deserialize<bool[]>(log.GetProperty("output").GetString()!)??throw new InvalidDataException();
            }
            return (Bits(0,10),Bits(1,v.ImprovementObserved?0:10),System.Text.Encoding.UTF8.GetString(patch));
        }
        var x=Read(a);
        var y=Read(b);
        var snippet=string.Join("\n",change.ReplaceLineEndings("\n").TrimEnd().Split('\n').Select(l=>"+"+l));
        if(!x.Before.SequenceEqual(y.Before) || x.Before.Length!=x.After.Length || x.Before.Length!=y.After.Length ||
           !x.Before.Any(z=>z) || x.Before.All(z=>z) || x.After.All(z=>z) || !y.After.All(z=>z) ||
           !y.Diff.Contains("\n"+snippet+"\n",StringComparison.Ordinal))
            throw new InvalidDataException("Unwitnessed insertion.");
        return new(b.BaseCommit,summary,change,x.Before,y.After);
    }

    public RepositoryRange[] Expand(JsonElement args)
    {
        if(args.ValueKind!=JsonValueKind.Object || args.EnumerateObject().Count()!=Pending.Count())
            throw new InvalidDataException("Expected all insertion groups.");
        var edits=new List<RepositoryRange>();
        foreach(var (name,sites) in groups)
        {
            string text;
            if(name==BoundGroup)text=match!.Change;
            else
            {
                if(!args.TryGetProperty(name,out var value) || value.ValueKind!=JsonValueKind.String)
                    throw new InvalidDataException("Missing insertion.");
                text=value.GetString()!;
                if(text=="$history")
                    text=BoundGroup==null && match!=null?match.Change:throw new InvalidDataException("No compatible evidence.");
            }
            if(string.IsNullOrWhiteSpace(text) || text.Length>16384 || text.Contains('\0'))throw new InvalidDataException("Invalid insertion.");
            var lines=text.ReplaceLineEndings("\n").TrimEnd().Split('\n');
            // A model sometimes echoes one of the displayed declarations after its insertion.
            // Strip only an exact final anchor, never approximate or remove body lines.
            if(name!=BoundGroup && sites.Any(site=>site.Text.Trim()==lines[^1].Trim()))
                lines=lines[..^1];
            if(!lines.Any(l=>l.Trim().Length>0))throw new InvalidDataException("Anchor without insertion.");
            if(singleLine.Contains(name))
            {
                var first=lines.First(l=>!string.IsNullOrWhiteSpace(l));
                if(sites.Any(site=>site.Text.Trim()==first.Trim()))throw new InvalidDataException("Duplicate declaration.");
                lines=[first];
            }
            var margin=lines.Where(l=>l.Trim().Length>0).Min(l=>l.Length-l.TrimStart().Length);
            foreach(var site in sites)
            {
                var prefix=site.Text[..(site.Text.Length-site.Text.TrimStart().Length)];
                var code=string.Join("\n",lines.Select(l=>string.IsNullOrWhiteSpace(l)?"":prefix+l[margin..]));
                edits.Add(site with { Text=code+"\n"+site.Text });
            }
        }
        return edits.ToArray();
    }
}
