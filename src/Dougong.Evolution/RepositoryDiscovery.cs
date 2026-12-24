using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Find candidate public functions using only the pinned tree and the issue.
/// The model can override the top ranked declaration. No checker inputs enter retrieval.</summary>
public sealed class RepositoryDiscovery
{
    public sealed record Site(string Path,int Line,string Declaration);
    public Site[] Sites { get; }
    // Only project away a separately delimited policy after binding a witnessed adapter.
    public string ModelProblem { get; }
    public string? BoundLimit { get; }
    public RepositoryLesson? Lesson { get; }
    private static HashSet<string> Terms(string text) => Regex.Matches(text.ToLowerInvariant(),@"[a-z][a-z0-9]{2,}")
        .Select(m=>m.Value switch {"cmd"=>"command","arg"=>"argument","num"=>"number",_=>m.Value}).Where(w=>w is not ("the" or "for" or "and" or "with" or "from" or "def" or "return" or "none" or "any")).ToHashSet();

    // Preserve word order in conversions, including conventional numeric abbreviations.
    private static string Phrase(string text) => " "+string.Join(" ",
        Regex.Matches(text.ToLowerInvariant(),@"[a-z]+|[0-9]+").Select(m=>m.Value switch
        {
            "bin"=>"binary", "oct"=>"octal", "dec"=>"decimal", "hex"=>"hexadecimal",
            _=>m.Value
        }))+" ";

    public RepositoryDiscovery(string index,string problem,RepositoryLesson[] history)
    {
        var sections=problem.ReplaceLineEndings("\n").Split("\n\nDelivery policy:",2,StringSplitOptions.None);
        var contract=sections[^1];
        var query=Terms(sections[0]);
        var policyTerms=Terms(contract);
        // Only an explicit, unique affine constraint can supply an adapter argument.
        // Never evaluate arbitrary text from an issue.
        var constraints=Regex.Matches(contract,@"(?<![=<>!])=\s*(?:\w+\.)?limit\s*([+-])\s*([1-9][0-9]{0,5})(?=\s*(?:[),;]|\.(?:\s|$)|$|[a-zA-Z]))")
            .Select(m=>$"limit {m.Groups[1].Value} {m.Groups[2].Value}").Distinct().ToArray();
        if(constraints.Length==1)BoundLimit=constraints[0];
        var title=sections[0].Split(new[]{':','.'},2)[0];
        var topic=Terms(title);
        var phrase=Phrase(title);
        var candidates=new List<(Site site,double score)>();
        foreach(var row in index.Split('\n'))
        {
            var parts=row.Split(':',4);
            if(parts.Length!=4 || !int.TryParse(parts[2],out var line) || line<1)continue;
            var path=parts[1];
            if(!Regex.IsMatch(path,@"\A[\w./-]+\.py\z") || Regex.IsMatch(path,@"(^|/)(tests?|docs?|examples?|vendor|build)(/|_)"))continue;
            var name=Regex.Match(parts[3],@"^def ([a-zA-Z]\w*)\(");
            if(!name.Success)continue;
            var words=Terms(name.Groups[1].Value);
            var hits=words.Intersect(query).Count();
            var score=10*words.Intersect(topic).Count()+2*Terms(path).Intersect(topic).Count()+4*hits+hits/(double)Math.Max(1,words.Count)+Terms(path).Intersect(query).Count()+.3*Terms(parts[3]).Intersect(query).Count();
            if(phrase.Contains(Phrase(name.Groups[1].Value),StringComparison.Ordinal) && words.Count>=2)
                score+=20;
            if(phrase.Contains(Phrase(Path.GetFileNameWithoutExtension(path)),StringComparison.Ordinal) && hits>0)
                score+=6;
            if(score>0)candidates.Add((new(path,line,parts[3]),score));
        }
        Sites=candidates.OrderByDescending(c=>c.score).ThenBy(c=>c.site.Path,StringComparer.Ordinal)
            .ThenBy(c=>c.site.Line).Take(6).Select(c=>c.site).ToArray();
        if(Sites.Length==0)throw new InvalidDataException("No relevant public declarations.");
        var ranked=history.Where(h=>h.Before.Length>=2 && h.Before.Length==h.After.Length &&
            h.Before.Any(x=>x) && !h.Before.All(x=>x) && h.After.All(x=>x) &&
            Regex.IsMatch(h.Change,@"\Adef [a-zA-Z_]\w*\(field, limit\):") && !problem.Contains(h.Summary,StringComparison.OrdinalIgnoreCase))
            .Select(h=>(lesson:h,words:Terms(h.Summary)))
            .Select(p=>(p.lesson,hits:p.words.Intersect(policyTerms).Count()))
            .OrderByDescending(p=>p.hits).Take(2).ToArray();
        if(BoundLimit!=null && ranked.Length>0 && ranked[0].hits>=3 && (ranked.Length==1 || ranked[0].hits>ranked[1].hits))
            Lesson=ranked[0].lesson;
        ModelProblem=Lesson is null ? problem : sections[0];
    }

    public JsonElement Schema=>Lesson!=null ? JsonSerializer.SerializeToElement(new {
        type="object",properties=new {site=new {type="integer",minimum=0,maximum=Sites.Length-1},expression=new {type="string",description="Report expression over computed_result (the final output, transformations already complete) and args (inputs)."}},
        required=new[]{"expression"},additionalProperties=false }) : JsonSerializer.SerializeToElement(new {
        type="object",properties=new {site=new {type="integer",minimum=0,maximum=Sites.Length-1},expression=new {type="string",description="Report expression over computed_result (the final output, transformations already complete) and args (inputs)."},policy=new {type="string"}},
        required=new[]{"expression","policy"},additionalProperties=false });

    public string Prompt(IReadOnlyDictionary<string,string> files)
    {
        var choices=Sites.Select((s,i)=>{
            var lines=files[s.Path].Split('\n');
            if(lines[s.Line-1]!=s.Declaration)throw new InvalidDataException("Declaration drift.");
            var name=s.Declaration.Split('(')[0][4..];
            return $"Site {i} {s.Path} (already computed: computed_result = {name}(*args))\n"+string.Join("\n",lines.Skip(s.Line-1).Take(3)
                .TakeWhile((l,j)=>j==0 || l.Length==0 || char.IsWhiteSpace(l[0]) || l.StartsWith(')')));
        });
        return string.Join("\n",choices)+(Lesson==null?"":"\nThe SDK handles the delivery policy. Return only the requested business expression and optional site.");
    }

    public RepositoryRange[] Expand(JsonElement args,string keyword)
    {
        var i=0;
        if(args.TryGetProperty("site",out var chosen) && (!chosen.TryGetInt32(out i) || (uint)i>=Sites.Length))throw new InvalidDataException("Unknown site.");
        var site=Sites[i];
        if(!Regex.IsMatch(keyword,@"\A[a-zA-Z_]\w{0,62}\z"))throw new InvalidDataException("Invalid extension keyword.");
        var expression=args.GetProperty("expression").GetString()!.Trim();
        if(expression.StartsWith("return ",StringComparison.Ordinal))expression=expression[7..];
        var parts=expression.ReplaceLineEndings("\n").Split('\n');
        var imports=string.Concat(parts.TakeWhile(l=>l.StartsWith("import ") || l.StartsWith("from ")).Select(l=>"        "+l+"\n"));
        expression=string.Join("\n",parts.Skip(imports.Count(c=>c=='\n'))).Trim();
        expression=Regex.Replace(expression,@"^report\s*=(?!=)\s*","");
        if(Regex.IsMatch(expression,@"\b(?:exec|eval|compile|__import__)\s*\("))
            throw new InvalidDataException("Dynamic execution is not a report expression.");
        if(string.IsNullOrWhiteSpace(expression))throw new InvalidDataException("Expected an expression.");
        if(Lesson!=null)
            args=JsonSerializer.SerializeToElement(new {policy=$"return _prior(ctx, {BoundLimit}, thunk)"});
        var lines=args.GetProperty("policy").GetString()!.ReplaceLineEndings("\n").TrimEnd().Split('\n');
        if(lines.Length>1 && Regex.IsMatch(lines[0],@"^def \w+\(ctx,\s*limit,\s*thunk\):$"))
            lines=lines[1..];
        if(lines.Length==1 && lines[0].TrimStart().StartsWith("_prior("))lines[0]="return "+lines[0].Trim();
        if(lines.Any(l=>l.StartsWith("def _prior(")) ||
            lines.All(string.IsNullOrWhiteSpace) || lines.Contains(site.Declaration))
            throw new InvalidDataException("Invalid decorator insertion.");
        var indent=lines.Where(l=>!string.IsNullOrWhiteSpace(l)).Min(l=>l.Length-l.TrimStart().Length);
        var body=string.Join("\n",lines.Select(l=>string.IsNullOrWhiteSpace(l)?"":"        "+l[indent..].TrimEnd()));
        var code="def _adapt_call(original):\n    from functools import wraps\n    def policy(ctx, limit, thunk):\n"+body+
            "\n    @wraps(original)\n    def adapted(*args, **kwargs):\n"+
            $"        extension = kwargs.pop('{keyword}', None)\n        computed_result = value = original(*args, **kwargs)\n"+
            "        if extension is None:\n            return value\n"+
            imports+$"        result = ({expression})\n        return policy(extension.state, extension.limit, lambda: extension.send(result))\n"+
            "    return adapted\n@_adapt_call";
        if(Regex.IsMatch(code,@"\b_prior\s*\("))
        {
            if(Lesson==null)throw new InvalidDataException("No prior available.");
            var factory=Lesson.Change.Split('(')[0][4..];
            var nested=string.Join("\n",Lesson.Change.TrimEnd().Split('\n').Select(l=>string.IsNullOrWhiteSpace(l)?"":"    "+l.TrimEnd()));
            code="def _prior(ctx, limit, thunk):\n"+nested+"\n    from types import SimpleNamespace\n"+
                $"    return {factory}('state', limit)(lambda owner: thunk())(SimpleNamespace(state=ctx))\n\n"+code;
        }
        return [new(site.Path,site.Line,site.Line,code+"\n"+site.Declaration)];
    }
}
