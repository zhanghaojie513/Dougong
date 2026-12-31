using System.Text.RegularExpressions;
using Site = Dougong.Evolution.RepositoryUpstream.Site;

namespace Dougong.Evolution;

/// <summary>Query-independent fields and document frequencies over the eligible pinned declarations.</summary>
internal sealed class RepositoryDeclarationIndex
{
    internal sealed record Document(Site Site,string Text,HashSet<string> Name,HashSet<string> Module,HashSet<string> Domain,
        HashSet<string> Parameters,HashSet<string> Description,HashSet<string> Body,HashSet<string> Calls,string[] Lines)
    {
        public int EndLine {get;init;}=Site.Line+Lines.Length;
    }
    internal readonly List<Document> Documents=[];
    internal readonly RepositoryCallGraph Graph=new();
    private readonly Dictionary<string,int> frequency=new(StringComparer.Ordinal);
    private static readonly HashSet<string> Stop=new("the and for with must should has this from that not are but use return returns function javascript python input value preserve keep instead using only code result into def class const var let async export default fail fails failing failed error".Split());
    private static readonly Regex Row=new(@"^[a-fA-F0-9]+[:-]([a-zA-Z0-9_./-]+\.(?:py|js))[:-](\d+)[:-](.*)$");
    private static readonly Regex Excluded=new(@"(^|/)(__tests__|tests?|docs?|examples?|vendor|dist|build|node_modules)(/|_)|\.(test|spec)\.|_(test|spec)\.py$",RegexOptions.IgnoreCase);
    private static readonly Regex Header=new(@"^(?:export )?(?:default )?(?:async )?(?:function|def|class|(?:const|let|var)(?=.*(?:function|=>|=\s*\w+\())) +(\w+)");
    private static readonly Regex Boundary=new(@"([a-z0-9])([A-Z])|([A-Z])([A-Z][a-z])");
    private static readonly Regex Token=new(@"[a-z]{3,}|[0-9]{3,}");
    private static readonly Regex Call=new(@"\b([A-Za-z_]\w*)\s*\(");

    internal static HashSet<string> Words(string text)
    {
        var result=new HashSet<string>(StringComparer.Ordinal);
        foreach(Match m in Token.Matches(Boundary.Replace(text,"$1$3 $2$4").ToLowerInvariant()))
        {
            var w=m.Value;
            if(Stop.Contains(w))continue;
            if(w.Length>5 && (w.EndsWith("ies") || w.EndsWith("ied")))w=w[..^3]+"y";
            else if(w.Length>3 && w.EndsWith('s') && !w.EndsWith("ss"))w=w[..^1];
            if(w.Length>5 && w.EndsWith("ing"))
            {
                w=w[..^3];
                if(w.Length>3 && w[^1]==w[^2] && "bdgmnprt".Contains(w[^1]))w=w[..^1];
            }
            else if(w.Length>5 && w.EndsWith("ed"))w=w[..^2];
            if(w.Length>5 && w.EndsWith("tion"))w=w[..^3];
            if(w.Length>5 && w.EndsWith("ly"))w=w[..^2];
            result.Add(w);
        }
        result.UnionWith(Abbreviations(text));
        return result;
    }

    // Preserve short mixed-case abbreviations lost to camel-case splitting.
    // The left boundary may itself be a camel-case transition (isNaN).
    internal static IEnumerable<string> Abbreviations(string text)
    {
        foreach(Match m in Regex.Matches(text,@"(?<![A-Z0-9])[A-Z][a-zA-Z]{1,4}[A-Z]s?(?![a-zA-Z0-9])"))
        {
            var raw=m.Value.TrimEnd('s');
            if(!raw.Any(char.IsLower) || Token.IsMatch(Boundary.Replace(raw,"$1$3 $2$4").ToLowerInvariant()))
                continue;
            var abbreviation=raw.ToLowerInvariant();
            if(!Stop.Contains(abbreviation))yield return abbreviation;
        }
    }

    internal double Weight(string word)=>1+Math.Log((Documents.Count+1d)/(1+frequency.GetValueOrDefault(word)));

    internal RepositoryDeclarationIndex(string index,bool deep=false)
    {
        foreach(var file in index.Split('\n').Select(line=>Row.Match(line)).Where(m=>m.Success)
            .GroupBy(m=>m.Groups[1].Value).OrderBy(g=>g.Key,StringComparer.Ordinal))
        {
            var path=file.Key;
            if(Excluded.IsMatch(path))continue;
            var lines=file.ToDictionary(m=>int.Parse(m.Groups[2].Value),m=>m.Groups[3].Value);
            Graph.AddFile(path,lines.OrderBy(x=>x.Key).Select(x=>x.Value));
            var python=path.EndsWith(".py",StringComparison.Ordinal);
            var module=Words(Path.GetFileNameWithoutExtension(path));
            var domain=Words(string.Join(" ",path.Split('/').SkipLast(1).TakeLast(2)));
            foreach(var (n,line) in lines)
            {
                var header=Header.Match(line);
                if(!header.Success)continue;
                var site=new Site(path,n,header.Groups[1].Value);
                var start=n+1;
                var declaration=line;
                if(python && line.Contains('(') && !line.Contains(')'))
                {
                    while(start<=n+24 && lines.TryGetValue(start,out var arg) &&
                          (arg.Length==0 || char.IsWhiteSpace(arg[0]) || arg.StartsWith(')')))
                    {
                        declaration+=" "+arg.Trim();
                        start++;
                        if(arg.Contains(')') && arg.TrimEnd().EndsWith(':'))break;
                    }
                }
                var body=Enumerable.Range(start,deep && python?400:64).TakeWhile(lines.ContainsKey).Select(i=>lines[i])
                    .TakeWhile(l=>l.Length==0 || char.IsWhiteSpace(l[0])).ToArray();

                var docs=python?body.Take(6):Enumerable.Range(1,48).Select(i=>n-i).TakeWhile(lines.ContainsKey)
                    .Select(i=>lines[i].Trim()).TakeWhile(l=>l.StartsWith('*') || l.StartsWith('/')).Where(l=>!l.Contains('@')).Reverse();
                var description=string.Join(" ",docs);
                var content=string.Join("\n",body);
                var parameters=declaration.IndexOf('(');
                var calls=Call.Matches(content).SelectMany(m=>Words(m.Groups[1].Value)).ToHashSet();
                Documents.Add(new(site,declaration+"\n"+content+"\n"+description,Words(site.Name),module,domain,
                    parameters<0?[]:Words(declaration[parameters..]),Words(description),Words(content),calls,body){EndLine=start+body.Length-1});
            }
        }
        var modules=Documents.Where(d=>d.Site.Path.EndsWith(".js") &&
            Path.GetFileNameWithoutExtension(d.Site.Path)==d.Site.Name).Select(d=>d.Site.Name).ToHashSet();
        Documents.RemoveAll(d=>d.Site.Path.EndsWith(".js") && modules.Contains(d.Site.Name) &&
            Path.GetFileNameWithoutExtension(d.Site.Path)!=d.Site.Name);
        foreach(var d in Documents)
        {
            Graph.Add(d.Site,d.Lines);
            foreach(var word in d.Name.Union(d.Module).Union(d.Domain).Union(d.Parameters).Union(d.Body).Union(d.Description))
                frequency[word]=frequency.GetValueOrDefault(word)+1;
        }
    }
}
