using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Preflight for edits that introduce unbound helper calls or drop a required initializer.</summary>
public static class RepositoryBinding
{
    public static RepositoryRange[] Reconcile(IReadOnlyDictionary<string,string> files,
        Dictionary<string,HashSet<int>> visible,RepositoryRange[] edits,string problem)
    {
        var result=new List<RepositoryRange>();
        foreach(var group in edits.GroupBy(e=>e.Path))
        {
            var source=files[group.Key];
            var lines=source.Split('\n');
            var python=group.Key.EndsWith(".py",StringComparison.Ordinal);
            var ruby=group.Key.EndsWith(".rb",StringComparison.Ordinal);
            var added=string.Join("\n",group.Select(e=>e.Text));
            var module=ruby?Regex.Match(source,@"(?m)^  module (\w+)\s*$"):Match.Empty;
            var helpers=Regex.Matches(added,@"(?m)^    def self\.(\w+)\(").Select(m=>m.Groups[1].Value)
                .Where(name=>!source.Contains("def self."+name+"(")).Distinct().ToArray();
            foreach(var e in group)
            {
                var text=e.Text;
                var original=lines[e.Start-1];
                if(e.Start==e.End && problem.Contains("UTF-8",StringComparison.OrdinalIgnoreCase))
                {
                    // Retain the bounded read. Only replace a newly invented text reader
                    // when the byte count and assignment target agree.
                    var m=Regex.Match(original,@"^(\s*)(\w+) = ((?:self\.)?\w+\.read_?[aA]ll\((\w+)\))$");
                    var proposed=Regex.Match(text,@"^\s*(\w+) = (?:self\.)?(read\w+)\((\w+)\)$");
                    if(m.Success && proposed.Success && proposed.Groups[1].Value==m.Groups[2].Value &&
                       proposed.Groups[3].Value==m.Groups[4].Value && proposed.Groups[2].Value.Contains("string",StringComparison.OrdinalIgnoreCase) &&
                       !source.Contains(proposed.Groups[2].Value) && !added.Contains("def "+proposed.Groups[2].Value))
                    {
                        if(python)text=original+".decode('utf-8')";
                        if(ruby && visible[group.Key].Any(n=>lines[n-1].Trim().StartsWith("Bytes.convert_to_string(")))
                            text=m.Groups[1].Value+m.Groups[2].Value+" = Bytes.convert_to_string("+m.Groups[3].Value+")";
                    }
                }
                if(python && problem.Contains("immutable",StringComparison.OrdinalIgnoreCase) &&
                    text.TrimStart().StartsWith("def __init__("))
                {
                    var match=Regex.Match(text,@"(?m)^( +)try:\n\1    self\.(\w+) = \2\n\1except AttributeError:\n(?:\1    #[^\n]*\n)*\1    pass$");
                    if(match.Success && lines[(e.Start-1)..e.End].Any(x=>x.Trim()=="self."+match.Groups[2].Value+" = "+match.Groups[2].Value))
                        text=text.Replace(match.Value,match.Groups[1].Value+"object.__setattr__(self, '"+match.Groups[2].Value+"', "+match.Groups[2].Value+")");
                }
                // A replacement may repeat the closing token immediately outside the range.
                // Require an unchanged block opener, equal indentation and one simple body line.
                if(ruby && e.End==e.Start+1 && e.End<lines.Length && visible[e.Path].Contains(e.End+1))
                {
                    var block=text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
                    var opener=Regex.Match(original,@"^( +)(?:if|unless) [^;]+$");
                    if(block.Length==3 && opener.Success && block[0]==original && block[2]==lines[e.End] &&
                       block[2]==opener.Groups[1].Value+"end" &&
                       Regex.IsMatch(block[1],@"^ +(?:raise|return) [^;]+$") &&
                       lines[e.End-1].TrimStart().Split(' ')[0]==block[1].TrimStart().Split(' ')[0])
                        text=block[0]+"\n"+block[1];
                }
                if(module.Success && Regex.Matches(source,@"(?m)^  module \w+").Count==1)
                {
                    foreach(var helper in helpers)
                        text=text.Replace("self.class."+helper+"(",module.Groups[1].Value+"."+helper+"(");
                    if(e.Start==e.End && original.Trim()=="end" && e.Start>1 &&
                       visible[e.Path].Contains(e.Start-1) && lines[e.Start-2].Trim().Length>0 &&
                       text.StartsWith(lines[e.Start-2]+"\n"+original+"\n") && text.Contains("def self."))
                        text=text[(lines[e.Start-2].Length+1)..];
                }
                result.Add(e with {Text=text});
            }
        }
        return result.ToArray();
    }
}
