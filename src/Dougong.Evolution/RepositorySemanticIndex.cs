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

    internal sealed record Decision(string Commit,RepositoryUpstream.Site Site,string Stage,double? Similarity=null,double? Threshold=null);
    internal sealed record Match(string Commit,double Similarity,double SourceOverlap,double Score,string? Invariant=null,string? Advice=null,RepositoryUpstream.Site? Site=null,bool AdvisoryOnly=false);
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

    // Similarity nominates candidates. The actual transfer requires one subject,
    // operation and condition together, inside one selected declaration.
    internal Match[] RankSites(string issue,RepositoryLesson[] history,RepositoryUpstream.Site[] sites,
        IReadOnlyList<(string Path,int Line,string Text)> rows,RepositoryUpstream.Site? target,List<Decision>? trace=null,
        bool symptomVerifiedTarget=false,string? reminder=null,string? constructorAdvice=null,string? presenceAdvice=null)
    {
        var result=new List<Match>();
        var query=RepositoryDeclarationIndex.Words(issue);
        foreach(var site in sites)
        {
            void Record(string commit,string stage,double? cosine=null,double? threshold=null)
                =>trace?.Add(new(commit,site,stage,cosine,threshold));
            void Skip(string reason)
            {
                foreach(var h in history)Record(h.Commit,reason);
            }
            var start=Enumerable.Range(0,rows.Count).FirstOrDefault(i=>rows[i].Path==site.Path &&
                rows[i].Line==site.Line,-1);
            if(start<0){Skip("hidden");continue;}
            string[] body;
            if(site.Path.EndsWith(".py",StringComparison.Ordinal))
            {
                var fileSlice=rows.Skip(start).TakeWhile(r=>r.Path==site.Path).Select(r=>r.Text).ToArray();
                var defIndent=RepositoryInvariant.LeadingIndent(rows[start].Text);
                var bodyOffset=RepositoryInvariant.TryExtractSignature(fileSlice,0,out var sigEnd,out _,out _,out _)?sigEnd+1
                    : RepositoryInvariant.TrySkipClassHeader(fileSlice,0,out var classEnd,out _)?classEnd+1
                    : 1;
                var declLines=new List<string>();
                string? tripleQuote=null;
                for(int i=1;i<bodyOffset && i<fileSlice.Length;i++)declLines.Add(fileSlice[i]);
                for(int i=bodyOffset;i<fileSlice.Length;i++)
                {
                    var text=fileSlice[i];
                    var wasInTriple=tripleQuote!=null;
                    if(!wasInTriple && !string.IsNullOrWhiteSpace(text) && RepositoryInvariant.LeadingIndent(text)<=defIndent)
                        break;
                    RepositoryInvariant.AdvancePythonTripleQuote(text,ref tripleQuote);
                    declLines.Add(text);
                }
                body=declLines.ToArray();
            }
            else
            {
                body=rows.Skip(start+1).TakeWhile(r=>r.Path==site.Path &&
                    !Regex.IsMatch(r.Text,@"^\s*(?:(?:async|export|default) +)*(?:def|class|function)\b|^(?:const|let|var) +\w+"))
                    .Select(r=>r.Text).ToArray();
            }
            if(body.Length==0){Skip("empty-body");continue;}
            var subject=RepositoryDeclarationIndex.Words(site.Name+" "+Path.GetFileNameWithoutExtension(site.Path));
            if(!(symptomVerifiedTarget && site==target) &&
               !subject.Overlaps(query) && RepositoryDeclarationIndex.Words(rows[start].Text+" "+string.Join(" ",body))
                .Intersect(query).Take(2).Count()<2){Skip("subject");continue;}
            result.AddRange(Rank(issue,history,body.Prepend(rows[start].Text),Record,site==target?reminder:null,site==target?constructorAdvice:null,site==target?presenceAdvice:null).Select(m=>m with {Site=site}));
        }
        // Preserve every site decision for recall audits, but only the shared target
        // participates in the margin check. A second name ranker could veto it.
        return result.Where(m=>m.Site==target).OrderByDescending(m=>m.Score).ThenBy(m=>m.Commit,StringComparer.Ordinal)
            .ThenBy(m=>m.Site!.Path,StringComparer.Ordinal).ThenBy(m=>m.Site!.Line).ToArray();
    }

    private static bool CompatibleTrigger(string issue,string summary)
    {
        // Boundary conditions are directional. A shared datatype or identical
        // indexing expression is not a witness for a different input domain.
        foreach(var group in new[]{"negative|below zero","positive|above zero","empty|vacant|blank",
            "null|none|undefined","(?<!below )(?<!above )zero","duplicate|repeated","missing|absent","overflow","unhashable"})
        {
            var pattern=@"\b(?:"+group+@")\b";
            if(Regex.IsMatch(summary,pattern,RegexOptions.IgnoreCase) &&
                !Regex.IsMatch(issue,pattern,RegexOptions.IgnoreCase))return false;
        }
        return true;
    }

    internal Match[] Rank(string issue,RepositoryLesson[] history,IEnumerable<string> lines,
        Action<string,string,double?,double?>? record=null,string? reminder=null,string? constructorAdvice=null,string? presenceAdvice=null)
    {
        var query=Vectors[Key(issue)];
        var statements=lines.ToArray();
        var source=statements.Select(Features).Where(f=>f.Count>0).ToArray();
        var ranked=new List<Match>();
        var candidates=history.Where(h=>h.Before.Any(x=>x) && h.Before.Any(x=>!x) &&
                h.Before.Length==h.After.Length && h.After.All(x=>x))
            .Select(h=>(Lesson:h,Similarity:Cosine(query,Vectors[Key(h.Summary)]))).ToArray();
        if(record!=null)
            foreach(var h in history.Except(candidates.Select(c=>c.Lesson)))record(h.Commit,"unverified",null,null);
        if(candidates.Length==0)return [];
        // Require separation from the query's background similarity to the
        // corpus, especially for encoders whose vectors share a common bias.
        var mean=candidates.Average(c=>c.Similarity);
        var deviation=Math.Sqrt(candidates.Average(c=>Math.Pow(c.Similarity-mean,2)));
        var threshold=candidates.Length>=4?Math.Max(.35,mean+deviation):.35;
        foreach(var (h,similarity) in candidates)
        {
            void Mark(string reason)=>record?.Invoke(h.Commit,reason,similarity,threshold);
            var separated=similarity>=threshold && (candidates.Length<4 || deviation>=1e-6);
            if(RepositoryPresence.Witness(h.Change))
            {
                var applicable=presenceAdvice!=null && RepositoryPresence.Requested(issue);
                Mark(!applicable?"contract-mismatch":separated?"eligible":"contract-below-threshold");
                if(applicable && separated)ranked.Add(new(h.Commit,similarity,1,.65*similarity+.35,"presence",presenceAdvice));
                continue;
            }
            if(RepositoryInvariant.Extract(h.Change) is {} invariant)
            {
                // Evaluate the contract even below the vector cut, so misses remain observable.
                var advisory=reminder!=null && invariant is {Kind:"negative",Effect:"raise ValueError"} && invariant.Requested(issue);
                // A direct constructor conversion needs no unrelated arithmetic in
                // another method to corroborate it. Keep the same vector threshold.
                var advice=advisory?reminder:invariant.Bind(issue,statements);
                if(advice==null && constructorAdvice!=null && invariant is {Kind:"negative",Effect:"raise ValueError"} &&
                   invariant.Requested(issue))advice=constructorAdvice;
                Mark(advice==null?"contract-mismatch":separated?"eligible":"contract-below-threshold");
                if(advice!=null && separated)
                    ranked.Add(new(h.Commit,similarity,1,.65*similarity+.35,invariant.Kind,advice,AdvisoryOnly:advisory));
                continue;
            }
            if(!separated){Mark("similarity");continue;}
            if(!CompatibleEffects(issue,h.Summary) || !CompatibleTrigger(issue,h.Summary)){Mark("obligation");continue;}
            if(!Regex.IsMatch(h.Change,@"(?m)^\+[^+\r\n]*\S")){Mark("no-addition");continue;}
            var topical=Terms(issue).Overlaps(Terms(h.Summary));
            if(!topical && similarity<.8){Mark("topic");continue;}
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
            if(overlap>=.85 && (topical && Terms(issue).Intersect(Terms(h.Summary)).Count()>=2 || similarity>=.8))
            {
                Mark("eligible");
                ranked.Add(new(h.Commit,similarity,overlap,.65*similarity+.35*overlap));
            }
            else Mark("operation");
        }
        return ranked.OrderByDescending(x=>x.Score).ThenBy(x=>x.Commit,StringComparer.Ordinal).ToArray();
    }
}
