using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Project historical presence guards only when both source and destination idioms were witnessed.</summary>
public sealed record RepositoryProjection(RepositoryRange[] Edits,string[] Evidence)
{
    public static RepositoryProjection Infer(string problem,IReadOnlyDictionary<string,string> files,
        Dictionary<string,HashSet<int>> shown,RepositoryLesson[] history)
    {
        var none=new RepositoryProjection([],[]);
        if (!problem.Contains("symbol keys",StringComparison.OrdinalIgnoreCase) ||
            !problem.Contains("string",StringComparison.OrdinalIgnoreCase) ||
            !problem.Contains("fallback",StringComparison.OrdinalIgnoreCase)) return none;
        var python=history.FirstOrDefault(h=>h.Change.Contains(".py\n") &&
            h.Change.Split('\n').Any(l=>Regex.IsMatch(l,@"^\+\s*if .*""\w+"" in \w+:$")));
        var ruby=history.FirstOrDefault(h=>h.Change.Contains(".rb\n") &&
            h.Change.Split('\n').Any(l=>Regex.IsMatch(l,@"^\+.*\b(\w+)\.key\?\(([^)]+)\) \? \1\[\2\] : ")));
        if (python==null || ruby==null || python.Commit==ruby.Commit) return none;
        var edits=new List<RepositoryRange>();
        foreach (var (path,code) in files.Where(p=>p.Key.EndsWith(".rb",StringComparison.Ordinal)))
        {
            var lines=code.Split('\n');
            foreach(int number in shown[path])
            {
                var line=lines[number-1];
                var m=Regex.Match(line,@"^(\s*\w+\((\w+)\.type, )(\w+)\[\2\.name\](, [\w, ]+\))$");
                if(!m.Success) continue;
                var name=m.Groups[2].Value+".name";
                var map=m.Groups[3].Value;
                var guard=$"({map}.key?({name}) ? {map}[{name}] : {map}[{name}.to_sym])";
                edits.Add(new(path,number,number,m.Groups[1].Value+guard+m.Groups[4].Value));
            }
        }
        return edits.Count==1 ? new(edits.ToArray(),[python.Commit,ruby.Commit]) : none;
    }
}
