using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Localize an issue without checker metadata or an API-name lookup.
/// Rank production declarations using their surrounding prose, body and path.</summary>
public static class RepositorySymptoms
{
    private static readonly HashSet<string> Stop=new("the and for with must should has this from that not are but use return returns function javascript python input value preserve keep instead using only code result into".Split());
    private static HashSet<string> Words(string text)=>Regex.Matches(Regex.Replace(text,@"([a-z])([A-Z])","$1 $2").ToLowerInvariant(),@"[a-z]{3,}")
        .Select(m=>m.Value).Where(x=>!Stop.Contains(x))
        .Select(x=>Regex.Replace(Regex.Replace(Regex.Replace(x,@"([bdgmnprt])\1(?=ing$)","$1"),@"(?<=...)(?:ies|ied)$","y"),@"(?<=...)(?:ing|ed|s|ive|ion|ly)$","")).ToHashSet();

    public static RepositoryUpstream.Site[] Locate(string index,string issue)
        => Locate(index,issue,out _);

    internal static RepositoryUpstream.Site[] Locate(string index,string issue,out RepositoryCallGraph.Edge[] edges)
    {
        var graph=new RepositoryCallGraph();
        var terms=Words(issue);
        // Expand common operation vocabulary separately from the original
        // query so aliases cannot displace its subject or change IDF weights.
        var concepts=new HashSet<string>();
        var actions=new HashSet<string>();
        foreach(var family in new[]{
            "swap exchange interchange", "max maximum largest greatest", "min minimum smallest least",
            "index indices position", "iterator iterable iter", "equal equality equivalent",
            "chunk partition split divide break group", "even evenly uniform", "last tail suffix",
            "first head prefix", "default fallback or", "assoc associate set assign",
            "lookup get retrieve", "array list", "unique distinct", "order sort", "concat join combine",
            "flatten flat", "reverse backwards", "accumulate cumulative scan", "remove delete drop"
        })
        {
            var words=Words(family);
            words.UnionWith(words.Where(w=>w.EndsWith('e')).Select(w=>w[..^1]).ToArray());
            if(words.Overlaps(terms))concepts.UnionWith(words);
            if(words.Overlaps(terms.Take(2)))actions.UnionWith(words);
        }
        // Keep compound names intact, including short connecting words that
        // disappear from the bag of words ("many-to-one" -> ManyToOne).
        var compounds=Regex.Matches(issue,@"\b[a-zA-Z]+(?:-[a-zA-Z]+)+\b")
            .Select(m=>m.Value.Replace("-","")).Where(w=>w.Length>=6).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var protocols=Regex.Matches(issue,@"__\w+__").Select(m=>m.Value).Distinct().ToArray();
        var literals=Regex.Matches(issue,"\"([^\"\n]{6,120})\"").Select(m=>m.Groups[1].Value).ToArray();
        var optional=Regex.IsMatch(issue,@"(?i)\b(?:optional|omitted|absent|missing)\b");
        var hashRisk=Regex.IsMatch(issue,@"(?i)\bunhashable\b");
        var recursive=Regex.IsMatch(issue,@"(?i)\brecurs(?:ion|ive|ively)\b");
        var acronyms=Regex.Matches(issue,@"\b[A-Z]{2,6}\b").Select(m=>m.Value).Distinct().ToArray();
        var contextScores=new Dictionary<RepositoryUpstream.Site,double>();
        var candidates=new List<(RepositoryUpstream.Site Site,HashSet<string> Signature,HashSet<string> Context,HashSet<string> Description,bool Literal,bool Protocol,HashSet<string> Parameters,HashSet<string>[] Operations,int Structure,bool HashOperation)>();
        foreach(var file in index.Split('\n').Select(line=>Regex.Match(line,@"^[a-fA-F0-9]+[:\-]([a-zA-Z0-9_./-]+\.(?:py|js))[:\-](\d+)[:\-](.*)$"))
            .Where(m=>m.Success).GroupBy(m=>m.Groups[1].Value))
        {
            if(Regex.IsMatch(file.Key,@"(?i)(^|/)(__tests__|tests?|docs?|examples?|vendor|dist|build)(/|_)|\.(test|spec)\."))continue;
            var lines=file.ToDictionary(m=>int.Parse(m.Groups[2].Value),m=>m.Groups[3].Value);
            graph.AddFile(file.Key,lines.Values);
            foreach(var (n,line) in lines)
            {
                var m=Regex.Match(line,@"^(?:export )?(?:default )?(?:async )?(?:function|def|class|(?:const|let|var)(?=.*(?:function|=>|=\s*\w+\())) (\w+)");
                if(!m.Success)continue;
                var name=m.Groups[1].Value;
                var python=file.Key.EndsWith(".py",StringComparison.Ordinal);
                var start=n+1;
                var declaration=line;
                // A closing parenthesis at column zero belongs to the
                // signature. It must not hide the entire body from the index.
                if(python && line.TrimEnd().EndsWith('('))
                {
                    while(start<=n+24 && lines.TryGetValue(start,out var arg) &&
                          (arg.Length==0 || char.IsWhiteSpace(arg[0])))start++;
                    if(lines.TryGetValue(start,out var close) && close.StartsWith(')'))
                    {
                        declaration=string.Join(" ",Enumerable.Range(n,start-n+1).Select(i=>lines[i].Trim()));
                        start++;
                    }
                    else start=n+1;
                }
                var body=Enumerable.Range(start,26).TakeWhile(lines.ContainsKey).Select(i=>lines[i])
                    .TakeWhile(l=>l.Length==0 || char.IsWhiteSpace(l[0])).ToArray();
                graph.Add(new(file.Key,n,name),Enumerable.Range(start,64).TakeWhile(lines.ContainsKey).Select(i=>lines[i]).TakeWhile(l=>l.Length==0 || char.IsWhiteSpace(l[0])));
                var docs=Enumerable.Range(1,48).Select(offset=>n-offset).TakeWhile(lines.ContainsKey)
                    .Select(i=>lines[i].Trim()).TakeWhile(l=>l.StartsWith('*') || l.StartsWith("/",StringComparison.Ordinal))
                    .Where(l=>!l.Contains('@')).Reverse();
                var summary=python?string.Join(" ",body.Take(5)):string.Join(" ",docs);
                var text=declaration+"\n"+string.Join("\n",body)+(python?"":"\n"+summary);
                var signature=Words(name+" "+Path.GetFileNameWithoutExtension(file.Key));
                // A verb derived from a noun (e.g. tokenize) often names the
                // operation while its documentation uses the noun.
                var roots=Words(name).Where(w=>w.Length>=7 && (w.EndsWith("ize",StringComparison.Ordinal) ||
                    w.EndsWith("ise",StringComparison.Ordinal))).Select(w=>w[..^3]).ToArray();
                signature.UnionWith(roots);
                var context=Words(text);
                var structure=0;
                if(compounds.Contains(name.Replace("_","")))structure+=90;
                // Documentation can describe the action more accurately than
                // an abbreviated symbol. Require the object as independent evidence.
                if(python)
                {
                    var synopsis=Words(summary);
                    var subjectWords=terms.Take(4).ToArray();
                    bool Related(string word)=>synopsis.Any(w=>w==word || w==word+"e" || word==w+"e" ||
                        (w.Length>=5 && word.Length>=5 && w[..5]==word[..5]));
                    if(subjectWords.Length>=2 && Related(subjectWords[0]) && Related(subjectWords[1]) &&
                       body.Any(l=>Regex.IsMatch(l,@"^ +(?:del |.*\.(?:pop|remove|discard)\()")))
                        structure+=90;
                    if(name.TrimStart('_').Length>=4 && terms.Any(t=>t.Length>name.Length &&
                        t.StartsWith(name,StringComparison.OrdinalIgnoreCase)) && subjectWords.Any(Related))
                        structure+=32;
                }
                // A hashability failure requires a hash-based operation. Look
                // beyond long Python docstrings but stop at the next declaration.
                var hashOperation=hashRisk && python && context.Intersect(terms).Count()>=2 &&
                   Enumerable.Range(n+1,64).TakeWhile(lines.ContainsKey).Select(i=>lines[i])
                       .TakeWhile(l=>l.Length==0 || char.IsWhiteSpace(l[0]))
                       .Any(l=>Regex.IsMatch(l,@"^\s*(?:return\s+|\w+\s*=\s*)(?:\w+\()?(?:set|frozenset|hash|dict\.fromkeys)\(\w+\)"));
                // Require the same optional parameter in both the signature
                // and a conditional, or a self-call with a matching type check.
                if(optional && python)
                {
                    var parameters=Regex.Matches(declaration,@"\b(\w+)\s*=\s*None\b");
                    structure+=parameters.Count(m=>body.Any(l=>Regex.IsMatch(l,
                        @"^\s*(?:if|elif)\s+.*\b"+m.Groups[1].Value+@"\b")))*10;
                }
                if(recursive && body.Any(l=>Regex.IsMatch(l,@"\b"+name+@"\s*\(")))
                {
                    structure+=10;
                    if(terms.Contains("type") && body.Any(l=>Regex.IsMatch(l,@"\b(?:typeof|isinstance)\b")))
                    {
                        structure+=20;
                        if(body.Any(l=>Regex.IsMatch(l,@"\b(?:typeof|isinstance)\b") &&
                           Words(l).Intersect(terms).Any(t=>t is "str" or "string" or "number" or "bool" or "int")))
                            structure+=30;
                    }
                }
                var operations=body.Select(l=>l.Split('#')[0].Split("//")[0])
                    .Select(l=>Regex.Matches(l,@"\b([A-Za-z_]\w*)\s*\(")
                        .SelectMany(call=>Words(call.Groups[1].Value)).ToHashSet())
                    .Where(set=>set.Count>0).ToArray();
                var description=Words(summary);
                if(structure==0 && !terms.Overlaps(signature) && !terms.Overlaps(context) && !concepts.Overlaps(signature) &&
                   !terms.Any(t=>t.Length>=4 && signature.Contains(t+"e")))continue;
                var site=new RepositoryUpstream.Site(file.Key,n,name);
                if(python)
                {
                    var nearby=string.Join(" ",Enumerable.Range(start,64).TakeWhile(lines.ContainsKey)
                        .Select(i=>lines[i]).TakeWhile(l=>l.Length==0 || char.IsWhiteSpace(l[0])));
                    var vocabulary=Words(nearby+" "+declaration);
                    var exact=terms.Count(vocabulary.Contains);
                    var relevant=concepts.Count(vocabulary.Contains);
                    var abbreviation=acronyms.Count(a=>Regex.IsMatch(nearby,@"\b"+a+@"\b"));
                    var compound=terms.Count(w=>w.Length>=4 && name.Contains(w,StringComparison.OrdinalIgnoreCase));
                    var factory=terms.Contains("callable") && Regex.IsMatch(nearby,@"\breturn +(?:lambda |[\w.]*getter\()") &&
                        Words(declaration).Overlaps(concepts);
                    if(factory || exact>=2 || abbreviation>0 || (relevant>=2 && exact>0))
                        contextScores[site]=exact*2+relevant+abbreviation*12+compound*5+(factory?20:0)+
                            terms.Count(description.Contains)*2;
                }
                candidates.Add((site,signature,context,description,literals.Any(v=>text.Contains(v,StringComparison.Ordinal)),
                    protocols.Any(v=>text.Contains(v,StringComparison.Ordinal)),Words(declaration),operations,structure,hashOperation));
            }
        }
        // A source module exporting its own name outranks generated bundles.
        var modules=candidates.Where(c=>c.Site.Path.EndsWith(".js",StringComparison.Ordinal)
            && Path.GetFileNameWithoutExtension(c.Site.Path)==c.Site.Name).Select(c=>c.Site.Name).ToHashSet();
        candidates.RemoveAll(c=>modules.Contains(c.Site.Name) && c.Site.Path.EndsWith(".js",StringComparison.Ordinal)
            && Path.GetFileNameWithoutExtension(c.Site.Path)!=c.Site.Name);
        var weights=terms.ToDictionary(t=>t,t=>Math.Log(1+(double)candidates.Count/(1+candidates.Count(c=>c.Context.Contains(t)))));
        var repeatedDiagnostic=candidates.Count(c=>c.Literal)>1;
        var subject=terms.Take(2).ToArray();
        var focus=terms.Take(5).ToArray();
        var uniqueDescriptions=focus.Take(3).Where(t=>candidates.Count(c=>c.Description.Contains(t))==1).ToHashSet();
        // Reward a subject phrase present in a single identifier, including
        // abbreviations. A prefix alone never adds a new candidate.
        static bool Covers(HashSet<string> words,string term) =>
            words.Contains(term) || (term.Length>=6 && words.Any(w=>w.Length>=3 &&
                (w.Length<term.Length && term.StartsWith(w,StringComparison.Ordinal) ||
                 w.Length==term.Length+1 && w.EndsWith(term,StringComparison.Ordinal))));
        var ranked=candidates.Select(c=>
        {
            var subjectMatch=subject.Length==2 && subject.All(w=>Covers(c.Signature,w)) &&
                subject.Any(c.Signature.Contains);
            var emphasis=subject.Length==2 && subject.All(c.Context.Contains)?2:1;
            // Allow adverbs and modifiers between words of a declaration.
            // Ignore the rest of the report here: it often describes other calls.
            var head=terms.Take(5).Where(t=>Covers(c.Signature,t)).ToArray();
            var phrase=head.Length>=2 && head.Any(c.Signature.Contains)
                ? 6*head.Sum(t=>weights[t]) : 0;
            var score=terms.Sum(w=>weights[w]*((c.Signature.Contains(w)?2:0)+
                (c.Context.Contains(w)?1:0)+(c.Description.Contains(w)?3:0)));
            // A requested diagnostic already present in several siblings is
            // weak evidence. Prefer a named operation and its parameter list.
            var python=c.Site.Path.EndsWith(".py",StringComparison.Ordinal);
            var name=Words(c.Site.Name);
            var op=focus.Where(t=>name.Contains(t) || t.Length>=4 && name.Contains(t+"e")).ToArray();
            double hint=c.Structure;
            // Require agreement between the opening symptom and the declaration.
            // Incidental mentions in callers should not outrank the actual operation.
            foreach(var term in focus.Where(t=>t.Length>=4 && c.Description.Contains(t)))
                if(name.Contains(term+"ize") || name.Contains(term+"ise"))
                    hint+=weights[term]*32;
            // Prefer the operation itself over a reference in adjacent prose.
            // Inflection can drop a silent e (rotating -> rotate).
            if(python && name.Count==1 && focus.Length>0 && name.Contains(focus[0]+"e"))
            {
                hint+=weights[focus[0]]*32;
                var domain=Words(string.Join(" ",c.Site.Path.Split('/').SkipLast(1).Select(d=>d.TrimEnd('s'))));
                hint+=focus.Skip(1).Where(domain.Contains).Sum(t=>weights[t])*22;
            }
            if(!python && name.Count>=2 && name.IsSubsetOf(terms))
                hint+=name.Sum(t=>weights[t])*6;
            // Match operations in the implementation even when the public
            // declaration is an unrelated alias. Require independent context.
            var callScore=c.Operations.Select(set=>
            {
                var matched=terms.Where(t=>t.Length>=4 && (set.Contains(t) || set.Contains(t+"e"))).ToArray();
                if(matched.Length>=2)return matched.Sum(t=>weights[t])*18;
                return matched.Length==1 && matched[0]==focus[0] ? weights[matched[0]]*10 : 0;
            }).DefaultIfEmpty().Max();
            if(python)hint+=callScore;
            if(python)
            {
                if(repeatedDiagnostic && !c.Site.Name.Contains('_') && name.Count==1 && op.Length>0)
                    hint+=op.Sum(t=>weights[t])*24;
                if(c.Protocol)hint+=30;
                if(op.Length>0 && focus.Length>=3 && focus.Take(3).All(t=>c.Parameters.Contains(t) || op.Contains(t)))
                    hint+=focus.Take(3).Sum(t=>weights[t])*6;
                var distinctive=uniqueDescriptions.Where(t=>c.Description.Contains(t) && (!c.Signature.Contains(t) || name.Contains(t))).ToArray();
                if(distinctive.Length>0 && focus.Count(c.Description.Contains)>=2)
                    hint+=distinctive.Sum(t=>weights[t])*10;
            }
            // Keep lexical ranking independent. A second retrieval pass
            // covers paraphrases and specialized implementations.
            var aliases=name.Count(concepts.Contains);
            var module=Path.GetFileNameWithoutExtension(c.Site.Path)==c.Site.Name;
            var semantic=(c.Structure>=90?30:0)+aliases*5+name.Count(terms.Contains)*3+
                Math.Min(4,c.Parameters.Count(terms.Contains))*2+
                Math.Min(4,c.Description.Count(terms.Contains))+(module?3:0);
            if(name.Count==1 && name.Overlaps(actions))semantic+=12;
            if(aliases>=2 && name.Count(terms.Contains)>=2)semantic+=12;
            if(name.Any(w=>focus.Any(t=>w==t+"ize" || w==t+"ise")))semantic+=18;
            if(aliases>0 && name.IsSubsetOf(concepts))semantic+=5;
            if(module && Regex.IsMatch(c.Site.Name,@"[a-z]Or$") && concepts.Contains("fallback"))semantic+=8;
            if(name.Any(w=>focus.Any(t=>t.Length>=5 && w.Length>t.Length && w.EndsWith(t,StringComparison.Ordinal))))
                semantic+=18;
            return (c.Site,c.HashOperation,Semantic:semantic,Score:hint+(c.Literal?repeatedDiagnostic?10:100:0)+emphasis*score+phrase+
                (subjectMatch?subject.Sum(w=>weights[w])*3:0));
        })
            .OrderByDescending(c=>c.HashOperation).ThenByDescending(c=>c.Score).ThenBy(c=>c.Site.Path,StringComparer.Ordinal).ThenBy(c=>c.Site.Line).ToArray();
        if(ranked.Length==0 || ranked[0].Score<=0)throw new InvalidDataException("No production evidence for these symptoms.");
        var primary=ranked.TakeWhile(r=>r.HashOperation==ranked[0].HashOperation && r.Score>=ranked[0].Score*.80);
        var alternatives=ranked.Where(r=>r.Semantic>=12 && r.HashOperation==ranked[0].HashOperation)
            .OrderByDescending(r=>r.Semantic);
        // Use remaining slots for independent context matches and callers.
        // Keep the same three-declaration scope, including for weak matches.
        var leader=ranked[0].Site;
        var leaderWords=Words(leader.Name);
        var callers=candidates.Where(c=>contextScores.ContainsKey(c.Site) &&
            c.HashOperation==ranked[0].HashOperation && c.Site!=leader)
            .Select(c=>(c.Site,Weight:contextScores[c.Site]+
                (c.Operations.Any(call=>leaderWords.Count>0 && call.SetEquals(leaderWords))?10:0)))
            .Where(c=>c.Weight>=12).OrderByDescending(c=>c.Weight).ThenBy(c=>c.Site.Path,StringComparer.Ordinal)
            .ThenBy(c=>c.Site.Line).Take(2).ToDictionary(c=>c.Site,c=>c.Weight);
        var selected=primary.Take(1).Concat(alternatives).Concat(primary)
            .Concat(ranked.Where(r=>callers.ContainsKey(r.Site)).OrderByDescending(r=>callers[r.Site]))
            .DistinctBy(r=>r.Site).Take(3).Select(r=>r.Site).ToArray();
        edges=graph.Expand(selected);
        selected=selected.Concat(edges.SelectMany(e=>new[]{e.Caller,e.Callee})).Distinct().ToArray();
        foreach(var site in selected)SdkPatchRules.Path(site.Path);
        return selected;
    }
}
