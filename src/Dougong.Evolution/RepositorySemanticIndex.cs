using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Host-computed sentence embeddings, bound to the exact problem and lesson texts in the approved batch.</summary>
public sealed record RepositorySemanticIndex(string Model, Dictionary<string,float[]> Vectors)
{
    public static string Key(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    internal void Validate(IEnumerable<string> inputs)
    {
        var keys=inputs.Select(Key).ToHashSet(StringComparer.Ordinal);
        if(string.IsNullOrWhiteSpace(Model) || Model.Length>128 || Vectors==null || !keys.SetEquals(Vectors.Keys))
            throw new InvalidDataException("Semantic index does not match batch texts.");
        var dimension=Vectors.Values.FirstOrDefault()?.Length??0;
        if(dimension is <2 or >4096 || Vectors.Values.Any(v=>v==null || v.Length!=dimension ||
            v.Any(x=>!float.IsFinite(x)) || !v.Any(x=>x!=0)))
            throw new InvalidDataException("Invalid sentence vectors.");
    }

    internal sealed record Match(string Commit,double Similarity,double SourceOverlap,double Score,string? Invariant=null,string? Advice=null);
    private static double Cosine(float[] a,float[] b)
    {
        double dot=0,x=0,y=0;
        for(int i=0;i<a.Length;i++){double u=a[i],v=b[i];dot+=u*v;x+=u*u;y+=v*v;}
        return dot/Math.Sqrt(x*y);
    }

    // Preserve operators and call names but erase local variable names. Require
    // evidence on the removed side, never infer a match from added code alone.
    private static HashSet<string> Features(string line)
    {
        var result=new HashSet<string>(StringComparer.Ordinal);
        // Prose and error messages do not establish a shared executable operation.
        if(Regex.IsMatch(line,@"^\s*(?:#|//|>>>|raise\b|throw\b|\w+(?:Error|Exception):)"))return result;
        line=Regex.Replace(line,@"'[^']*'|""[^""]*""","_");
        var tokens=Regex.Matches(line,@"[a-zA-Z_]\w*|\d+|==|!=|<=|>=|&&|\|\||[^\s]").Select(m=>m.Value).ToArray();
        for(int i=0;i<tokens.Length;i++)
        {
            var t=tokens[i];
            if(!char.IsLetter(t[0]) && t[0]!='_')continue;
            if(i+1<tokens.Length && tokens[i+1]=="(") result.Add("call:"+t);
            else if(t is not ("if" or "return" or "yield" or "None" or "null" or "true" or "false" or "not" or "in" or "is"))
                tokens[i]="_";
        }
        for(int i=0;i+3<=tokens.Length;i++)
            if(tokens[i..(i+3)].Any(t=>t is not ("_" or "," or "(" or ")" or "." or ":")))
                result.Add(string.Join(" ",tokens[i..(i+3)]));
        return result;
    }

    // A common call or a control-flow keyword alone says little about the
    // failure. Require the operation and its operands to agree in one line.
    private static bool Corroborates(HashSet<string> old,HashSet<string> current)
    {
        var shared=old.Intersect(current).ToArray();
        if(shared.Length<2)return false;
        var calls=old.Where(x=>x.StartsWith("call:",StringComparison.Ordinal)).ToArray();
        if(calls.Length>0 && !calls.Any(current.Contains))return false;
        return shared.Any(x=>x.StartsWith("call:",StringComparison.Ordinal) ||
            Regex.IsMatch(x,@"[\[\]+*/%<>=!&|\d-]|\b(?:in|is|not|None|null|true|false)\b"));
    }

    private static HashSet<string> Terms(string text)=>Regex.Matches(text.ToLowerInvariant(),@"[a-z]{4,}")
        .Select(m=>m.Value.TrimEnd('s')).Where(t=>t is not ("should" or "with" or "when" or "that" or "from" or
            "return" or "preserve" or "input" or "output" or "value" or "must" or "keep" or "before" or "after"))
        .ToHashSet(StringComparer.Ordinal);

    // Related code is insufficient to transfer a preservation or removal
    // requirement. Confirm the requested action and object, including polarity.
    private static bool CompatibleEffects(string issue,string summary)
    {
        static IEnumerable<(bool Retain,string Object)> Effects(string text)
        {
            foreach(System.Text.RegularExpressions.Match action in Regex.Matches(text.ToLowerInvariant(),
                @"(?:^|[.,;:]\s*|\b(?:please|must|should|and|but|while) +)(?<no>(?:do not|never|must not) )?(?:(?<keep>retain|keep|preserve|include)|remove|drop|discard|exclude|omit) +(?<args>[^.,;\n]+)"))
            {
                var objects=Regex.Split(action.Groups["args"].Value,@"\b(?:but|and|while|instead|in|on|from|for|with|when|during|at|to|by)\b")[0];
                // A shared modifier alone does not identify the affected object.
                var head=Regex.Match(objects,@"[a-z]+\s*$").Value.Trim().TrimEnd('s');
                yield return (action.Groups["keep"].Success!=action.Groups["no"].Success,head);
            }
        }
        var requested=Effects(issue).ToArray();
        foreach(var obligation in Effects(summary))
        {
            var related=requested.Where(r=>r.Object.Length>0 && r.Object==obligation.Object).ToArray();
            if(related.Length==0 || related.Any(r=>r.Retain!=obligation.Retain))return false;
        }
        return true;
    }

    internal Match[] Rank(string issue,RepositoryLesson[] history,IEnumerable<string> lines)
    {
        var query=Vectors[Key(issue)];
        var statements=lines.ToArray();
        var source=statements.Select(Features).Where(f=>f.Count>0).ToArray();
        var ranked=new List<Match>();
        var candidates=history.Where(h=>h.Before.Any(x=>x) && h.Before.Any(x=>!x) &&
                h.Before.Length==h.After.Length && h.After.All(x=>x))
            .Select(h=>(Lesson:h,Similarity:Cosine(query,Vectors[Key(h.Summary)]))).ToArray();
        if(candidates.Length==0)return [];
        // Require separation from the query's background similarity to the
        // corpus, especially for encoders whose vectors share a common bias.
        var mean=candidates.Average(c=>c.Similarity);
        var deviation=Math.Sqrt(candidates.Average(c=>Math.Pow(c.Similarity-mean,2)));
        var threshold=candidates.Length>=4?Math.Max(.35,mean+deviation):.35;
        foreach(var (h,similarity) in candidates)
        {
            if(similarity<threshold || (candidates.Length>=4 && deviation<1e-6))continue;
            if(RepositoryInvariant.Extract(h.Change) is {} invariant)
            {
                if(invariant.Bind(issue,statements) is {} advice)
                    ranked.Add(new(h.Commit,similarity,1,.65*similarity+.35,invariant.Kind,advice));
                continue;
            }
            if(!CompatibleEffects(issue,h.Summary))continue;
            var topical=Terms(issue).Overlaps(Terms(h.Summary));
            if(!topical && similarity<.8)continue;
            var removed=h.Change.Split('\n').Where(l=>l.StartsWith('-') && !l.StartsWith("---",StringComparison.Ordinal))
                .Select(l=>Features(l[1..])).Where(f=>f.Count>0).ToArray();
            double overlap=0;
            foreach(var old in removed)
            foreach(var current in source)
            {
                var shared=old.Count(current.Contains);
                if(shared<2 || !Corroborates(old,current))continue;
                overlap=Math.Max(overlap,2d*shared/(old.Count+current.Count));
            }
            // Partial code matches need independent domain vocabulary.
            // A pure paraphrase is eligible only with strong vector and code agreement.
            if(overlap>=.6 && (topical || (similarity>=.8 && overlap>=.85)))ranked.Add(new(h.Commit,similarity,overlap,.65*similarity+.35*overlap));
        }
        return ranked.OrderByDescending(x=>x.Score).ThenBy(x=>x.Commit,StringComparer.Ordinal).ToArray();
    }
}
