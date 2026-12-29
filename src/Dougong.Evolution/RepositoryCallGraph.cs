using System.Text.RegularExpressions;
using Site = Dougong.Evolution.RepositoryUpstream.Site;

namespace Dougong.Evolution;

/// <summary>Bounded static relationships in the pinned source index. Never resolve a dynamic or ambiguous call.</summary>
internal sealed class RepositoryCallGraph
{
    internal sealed record Edge(Site Caller,Site Callee);
    private readonly Dictionary<Site,string[]> calls=[];
    private readonly Dictionary<string,Dictionary<string,(string Module,string Name)>> imports=new(StringComparer.Ordinal);

    internal void AddFile(string path,IEnumerable<string> lines)
    {
        var names=imports[path]=new(StringComparer.Ordinal);
        foreach(var line in lines)
        {
            var py=Regex.Match(line,@"^from ([.\w]+) import (\w+)(?: as (\w+))?\s*$");
            if(py.Success)
            {
                var module=py.Groups[1].Value;
                if(module.StartsWith("..",StringComparison.Ordinal))continue;
                var relative=module.StartsWith('.');
                module=module.TrimStart('.').Replace('.','/')+".py";
                if(relative)module=path[..(path.LastIndexOf('/')+1)]+module;
                names[py.Groups[3].Success?py.Groups[3].Value:py.Groups[2].Value]=(module,py.Groups[2].Value);
            }
            var js=Regex.Match(line,"^import \\{\\s*(\\w+)(?: as (\\w+))?\\s*\\} from ['\"]\\./([\\w/.-]+)['\"]");
            if(js.Success)
            {
                var module=path[..(path.LastIndexOf('/')+1)]+js.Groups[3].Value;
                if(!module.EndsWith(".js",StringComparison.Ordinal))module+=".js";
                names[js.Groups[2].Success?js.Groups[2].Value:js.Groups[1].Value]=(module,js.Groups[1].Value);
            }
        }
    }

    internal void Add(Site site,IEnumerable<string> body)
    {
        var names=new HashSet<string>(StringComparer.Ordinal);
        bool doc=false;
        foreach(var line in body)
        {
            if(line.Contains("\"\"\"",StringComparison.Ordinal))
            {
                if(Regex.Matches(line,"\"\"\"").Count%2==1)doc=!doc;
                continue;
            }
            if(doc)continue;
            var code=Regex.Replace(line,@"'[^']*'|""[^""]*""|`[^`]*`|#.*|//.*","");
            foreach(Match m in Regex.Matches(code,@"(?<![.\w])([A-Za-z_]\w*)\s*\("))
                if(names.Count<64)names.Add(m.Groups[1].Value);
        }
        calls[site]=names.ToArray();
    }

    internal Edge[] Expand(Site[] roots) => Expand(roots, out _);

    internal Edge[] Expand(Site[] roots, out Edge[] direct, IReadOnlyDictionary<Site,double>? relevance=null)
    {
        var symbols=calls.Keys.ToLookup(s=>(s.Path,s.Name));
        var byName=calls.Keys.ToLookup(s=>s.Name);
        var edges=new List<Edge>();
        foreach(var (caller,names) in calls)
        foreach(var name in names)
        {
            var local=symbols[(caller.Path,name)].Take(2).ToArray();
            if(local.Length==0 && imports[caller.Path].TryGetValue(name,out var import))
                local=byName[import.Name].Where(s=>s.Path==import.Module ||
                    s.Path.EndsWith("/"+import.Module,StringComparison.Ordinal)).Take(2).ToArray();
            if(local is [var callee] && caller!=callee)edges.Add(new(caller,callee));
        }
        var seen=roots.ToHashSet();
        var chosen=new List<Edge>();
        // Allocate the same two slots to implementations first. An incoming
        // caller of a secondary root must not crowd out a two-hop delegate.
        for(int hop=0;hop<2;hop++)
        {
            var next=edges.Where(e=>seen.Contains(e.Caller)!=seen.Contains(e.Callee))
                .OrderByDescending(e=>seen.Contains(e.Caller))
                .ThenByDescending(e=>relevance?.GetValueOrDefault(seen.Contains(e.Caller)?e.Callee:e.Caller)??0)
                .ThenBy(e=>e.Caller.Path,StringComparer.Ordinal)
                .ThenBy(e=>e.Caller.Line).ThenBy(e=>e.Callee.Line).FirstOrDefault();
            if(next==null)break;
            seen.Add(next.Caller);
            seen.Add(next.Callee);
            chosen.Add(next);
        }
        chosen.AddRange(edges.Where(e=>seen.Contains(e.Caller) && seen.Contains(e.Callee) && !chosen.Contains(e)));
        // The model context limit is not a limit on required regression coverage.
        direct=edges.Where(e=>seen.Contains(e.Caller)).Distinct().ToArray();
        return chosen.ToArray();
    }
}
