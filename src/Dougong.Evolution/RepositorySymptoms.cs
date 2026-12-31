using System.Text.RegularExpressions;
using static Dougong.Evolution.RepositoryDeclarationIndex;
using Site = Dougong.Evolution.RepositoryUpstream.Site;

namespace Dougong.Evolution;

/// <summary>Rank independent name, context and operational evidence before bounded graph expansion.</summary>
public static class RepositorySymptoms
{
    private static readonly HashSet<string>[] Families=new[]{
        "swap exchange interchange", "max maximum largest greatest", "min minimum smallest least",
        "index indices position", "iterator iterable iter", "equal equality equivalent",
        "chunk partition split divide break group", "even evenly uniform", "last tail suffix",
        "first head prefix", "default fallback", "assoc associate set assign", "lookup get retrieve",
        "array list", "unique distinct", "order sort", "concat join combine", "flatten flat",
        "reverse backwards", "accumulate cumulative scan", "remove delete drop",
        "recursive recursion recurse"
    }.Select(Words).ToArray();
    private static bool Related(string a,string b)=>a==b || a==b+"e" || b==a+"e" ||
        (a.Length>=4 && (b==a+"ize" || b==a+"ise")) ||
        (Math.Min(a.Length,b.Length)>=3 && Math.Max(a.Length,b.Length)>=6 &&
         (a.StartsWith(b,StringComparison.Ordinal) || b.StartsWith(a,StringComparison.Ordinal)));

    private static bool MatchesToken(string a,string b)=>Related(a,b) ||
        Families.Any(f=>f.Any(w=>Related(a,w)) && f.Any(w=>Related(b,w)));

    // A shortened identifier is evidence only alongside an exact token.
    private static bool Abbreviates(string word,string shortName)
    {
        if(shortName.Length<3 || word.Length<shortName.Length+2 || shortName[0]!=word[0])return false;
        int j=0;
        foreach(var c in word)
            if(c==shortName[j] && ++j==shortName.Length)return true;
        return false;
    }

    internal sealed record Hit(Site Site,double Identity,double Context,double Operation,double Anchor,int Coverage)
    {
        internal double Spectrum {get;init;}
        internal double Score=>Spectrum+Anchor+Identity+Context+Operation;
    }

    internal static Hit[] Rank(RepositoryDeclarationIndex index,string issue)
    {
        var terms=Words(issue).ToArray();
        var weights=terms.Select((t,i)=>index.Weight(t)*(i<5?1.0:.45)).ToArray();
        var families=Families.Where(f=>terms.Any(t=>f.Any(w=>Related(t,w)))).ToArray();
        var literals=Regex.Matches(issue,"\"([^\"\\n]{6,120})\"|__\\w+__").Select(m=>m.Value.Trim('"')).ToArray();
        var compounds=Regex.Matches(issue,@"\b[a-zA-Z]+(?:-[a-zA-Z]+)+\b")
            .Select(m=>m.Value.Replace("-","")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hashRisk=Regex.IsMatch(issue,@"(?i)\bunhashable\b");
        // Keep short words inside multi-word identifiers even when they are
        // stopwords on their own. Recognize both joined and separated spellings.
        var phrases=RepositoryTargetPolicy.Phrases(issue);
        var presence=RepositoryPresence.Requested(issue);
        var words=Regex.Matches(issue.ToLowerInvariant(),@"[a-z]+").Select(m=>m.Value).ToArray();
        var initials=words.Select(s=>s[0]).ToArray();
        var acronyms=Enumerable.Range(0,Math.Max(0,words.Length-2)).Select(i=>new string(initials,i,3)).ToHashSet();
        var numericRole=Regex.Match(issue,@"(?i)\bnegative (?:or zero )?(\w+)\b").Groups[1].Value;
        var results=new List<Hit>();
        foreach(var d in index.Documents)
        {
            double name=0,context=0,operation=0;
            int matches=0,coverage=0,calls=0;
            var companion=d.Name.Overlaps(terms);
            double domain=0;
            for(int i=0;i<terms.Length;i++)
            {
                var term=terms[i];
                var w=weights[i];
                var exact=d.Name.Contains(term);
                var lexical=exact || d.Name.Any(n=>Related(n,term) || companion && Abbreviates(term,n));
                if(d.Domain.Contains(term))domain+=w*3;
                if(lexical && d.Name.Any(n=>n==term+"ize" || n==term+"ise"))name+=w*6;
                var module=d.Module.Contains(term);
                var parameter=d.Parameters.Contains(term);
                var description=d.Description.Contains(term);
                var body=d.Body.Contains(term);
                var call=d.Calls.Any(c=>Related(c,term));
                if(lexical){name+=w*(exact?5:4);matches++;}
                else if(families.Any(f=>f.Overlaps(d.Name) && f.Any(t=>Related(term,t))))name+=w*2.5;
                if(module)name+=w*1.5;
                if(parameter)context+=w*2;
                if(description)context+=w*2;
                if(body)context+=w;
                if(call){operation+=w;calls++;}
                if(lexical || module || parameter || description || body || call)coverage++;
            }
            if(matches>1)name*=1.6;
            if(name>0 || coverage>=2)name+=domain;
            if(matches>0 && matches>=d.Name.Count)name*=1.3;
            if(calls>=2)operation*=5;
            if(name>0 && context>0)context*=1.25;
            if(d.Site.Name.StartsWith('_'))name*=.85;
            var anchor=literals.Any(s=>d.Text.Contains(s,StringComparison.Ordinal))?500:0;
            var exactPhrase=phrases.Contains(d.Site.Name.Replace("_","")) &&
                (!d.Name.Overlaps(terms) || d.Site.Name.Split('_').Any(w=>w.Length is 1 or 2));
            var hasMoreSpecificSibling=exactPhrase && index.Documents.Any(other=>
                other.Site.Path==d.Site.Path &&
                other.Site.Name.StartsWith(d.Site.Name+"_",StringComparison.OrdinalIgnoreCase) &&
                Words(other.Site.Name[(d.Site.Name.Length+1)..]) is {Count:>0} extra &&
                extra.All(n=>terms.Any(t=>MatchesToken(n,t))));
            if(exactPhrase && !hasMoreSpecificSibling)
                anchor+=100;
            else if(!exactPhrase && d.Site.Name.Contains('_',StringComparison.Ordinal))
            {
                var parts=d.Site.Name.Split('_',StringSplitOptions.RemoveEmptyEntries);
                for(int k=parts.Length-1;k>=2;k--)
                {
                    var prefixParts=parts.Take(k).ToArray();
                    var prefix=string.Concat(prefixParts);
                    var prefixWords=Words(string.Join("_",prefixParts));
                    var prefixQualifies=phrases.Contains(prefix) &&
                        (!prefixWords.Overlaps(terms) || prefixParts.Any(w=>w.Length is 1 or 2));
                    var suffixTokens=Words(string.Join("_",parts.Skip(k)));
                    if(prefixQualifies && suffixTokens.Count>0 &&
                       suffixTokens.All(n=>terms.Any(t=>MatchesToken(n,t))))
                    {
                        anchor+=100;
                        break;
                    }
                }
            }
            if(compounds.Contains(d.Site.Name.Replace("_","")))anchor+=200;
            // A rare module name corroborated by the package and implementation
            // should survive generic matches in unrelated declarations.
            if(terms.Length>0 && d.Module.Contains(terms[0]) && index.Weight(terms[0])>=3 &&
               d.Description.Contains(terms[0]) && d.Domain.Overlaps(terms) &&
               d.Body.Except(d.Module).Except(d.Domain).Intersect(terms).Any())anchor+=150;
            if(d.Parameters.Overlaps(terms) && d.Description.Intersect(terms).Count()>=2 &&
               d.Lines.Any(l=>Regex.IsMatch(l,@"^ +yield\s")) && terms.Contains("yield"))anchor+=65;
            if(numericRole.Length>=3 && d.Parameters.Contains(numericRole) &&
               d.Lines.Any(l=>Regex.IsMatch(l,$@"\*\s*{Regex.Escape(numericRole)}\b")))anchor+=90;
            if(d.Name.Intersect(d.Module).Any(w=>acronyms.Contains(w)) &&
               d.Name.Overlaps(terms) && d.Description.Intersect(terms).Count()>=2)anchor+=100;
            if(presence && coverage>=2 && d.Lines.Any(l=>RepositoryPresence.Role(issue,l)!=null))anchor+=150;
            if(hashRisk && coverage>=2 && Regex.IsMatch(d.Text,@"\b(set|frozenset|hash|dict\.fromkeys)\("))anchor+=150;
            if(name+context+operation+anchor<=0)continue;
            results.Add(new(d.Site,name,context,operation,anchor,coverage));
        }
        return results.OrderByDescending(r=>r.Score).ThenByDescending(r=>r.Coverage)
            .ThenBy(r=>r.Site.Path,StringComparer.Ordinal).ThenBy(r=>r.Site.Line).ToArray();
    }

    public static Site[] Locate(string index,string issue)=>Locate(index,issue,out _);

    internal static Site[] Locate(string index,string issue,out RepositoryCallGraph.Edge[] edges)
        => Locate(index,issue,out edges,out _);

    internal static Site[] Locate(string index,string issue,out RepositoryCallGraph.Edge[] edges,
        out RepositoryCallGraph.Edge[] direct)
        => Locate(index,issue,out edges,out direct,out _);

    internal static Site[] Locate(string index,string issue,out RepositoryCallGraph.Edge[] edges,
        out RepositoryCallGraph.Edge[] direct,out Hit[] ranked,RepositoryCoverage? coverage=null)
    {
        var corpus=new RepositoryDeclarationIndex(index,coverage!=null || RepositoryPresence.Requested(issue));
        ranked=coverage?.Rank(corpus)??Rank(corpus,issue);
        if(ranked.Length==0)throw new InvalidDataException("No production evidence for these symptoms.");
        var best=ranked[0];
        var eligible=ranked.Where(h=>h.Score>=best.Score*.32 && (h.Coverage>=2 ||
            h.Score>=best.Score*.65 || h.Identity>0 && h.Coverage==0)).ToArray();
        // Reserve space for a different retrieval channel before filling by overall rank.
        var identity=eligible.Where(h=>h.Identity>0).OrderByDescending(h=>h.Identity).Take(1);
        var context=eligible.Where(h=>h.Coverage>=2).OrderByDescending(h=>h.Context+h.Operation).Take(1);
        // A unique exact abbreviation in a declaration name supplies its
        // own evidence even if generic body matches dominate the score.
        var abbreviations=Abbreviations(issue).ToHashSet(StringComparer.Ordinal);
        var named=abbreviations.Count==0 ? [] : ranked.Where(h=>Words(h.Site.Name).Overlaps(abbreviations)).Take(2).ToArray();
        var roots=coverage!=null ? ranked.Take(4).Select(h=>h.Site).ToArray() : ranked.Take(1).Concat(named.Length==1?named:[]).Concat(identity).Concat(context).Concat(eligible)
            .Select(h=>h.Site).Distinct().Take(3).ToArray();
        edges=corpus.Graph.Expand(roots,out direct,ranked.ToDictionary(h=>h.Site,h=>h.Score));
        var selected=roots.Concat(edges.SelectMany(e=>new[]{e.Caller,e.Callee})).Distinct().ToArray();
        foreach(var site in selected)SdkPatchRules.Path(site.Path);
        return selected;
    }
}
