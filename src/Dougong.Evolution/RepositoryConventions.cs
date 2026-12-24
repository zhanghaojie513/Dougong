using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Correct locally witnessed calling conventions without reading verifier output.</summary>
internal static class RepositoryConventions
{
    private static readonly Regex Reversed = new(
        """(?<type>[A-Z]\w*)\.new\((?<message>"[^"\n]*"|'[^'\n]*'), *(?<owner>[A-Z]\w*)::(?<code>[A-Z_]+)\)""",
        RegexOptions.NonBacktracking);
    private static readonly string[] Modules=["uuid","json","math","struct","datetime","decimal","collections","itertools"];

    internal static RepositoryRange[] Apply(string source,string problem,RepositoryRange[] edits)
    {
        string added=string.Join("\n",edits.Select(e=>e.Text));
        var result=new List<RepositoryRange>();
        foreach(var edit in edits)
        {
            string text=edit.Text;
            if(edit.Path.EndsWith(".rb",StringComparison.Ordinal))
            {
                text=RepositoryEffects.Restore(source,text);
                // Resolve an exception constant introduced in a separate class edit.
                text=Regex.Replace(text,@"(?m)^( +raise )([A-Z]\w*)\.new\(([A-Z][A-Z0-9_]*),",m=>
                {
                    var owner=m.Groups[2].Value;
                    var code=m.Groups[3].Value;
                    if(Regex.IsMatch(source,$@"\b{code}\b"))return m.Value;
                    var definitions=edits.Where(e=>Regex.IsMatch(e.Text,$@"(?m)^ +{code} *= *\d+ *$")).ToArray();
                    if(definitions.Length!=1)return m.Value;
                    var lines=source.Split('\n');
                    var index=definitions[0].Start-1;
                    if(index<1 || !Regex.IsMatch(lines[index-1],$@"^ *class {owner} *<") ||
                       !Regex.IsMatch(lines[index],@"^ +[A-Z_]+ *= *\d+"))return m.Value;
                    return m.Groups[1].Value+owner+".new("+owner+"::"+code+",";
                });
                text=Reversed.Replace(text,m=>
                {
                    var type=m.Groups["type"].Value;
                    var code=type+"::"+m.Groups["code"].Value;
                    var prefix=type+".new("+code+",";
                    if(type!=m.Groups["owner"].Value || source.Split(prefix).Length<3 ||
                       source.Contains(".new("+m.Groups["message"].Value+", "+code,StringComparison.Ordinal))return m.Value;
                    return prefix+" "+m.Groups["message"].Value+")";
                });
                if(Regex.IsMatch(problem,@"(?i)\bexact(?:ly)? (?:same )?(?:class|type)\b") &&
                   source.Contains("def ==(other)",StringComparison.Ordinal))
                    text=Regex.Replace(text,@"(?m)^( +return false unless other\.)is_a\?\(self\.class\)$","$1instance_of?(self.class)");
            }
            if(edit.Path.EndsWith(".py",StringComparison.Ordinal))
            {
                // A close that clears the handle must not be followed by a
                // second timeout restoration through that same field in finally.
                if(Regex.IsMatch(source,@"(?m)^( +)def close\(self\):\n\1    if self\.handle:\n\1        self\.handle\.close\(\)\n\1        self\.handle = None$"))
                    text=Regex.Replace(text,@"(?m)^( +)(self\.handle\.settimeout\(\w+\))\n\1self\.close\(\)\n\1return False\n(?:[^\n]*\n){0,6}?( +)finally:\n\3    \2$",
                        m=>m.Value[..m.Value.LastIndexOf('\n')]+"\n"+m.Groups[3].Value+"    if self.handle is not None:\n"+m.Groups[3].Value+"        "+m.Groups[2].Value,
                        RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
                foreach(var module in Modules)
                {
                    if(!problem.Contains(module+".",StringComparison.Ordinal) ||
                       Regex.IsMatch(source+ "\n"+added,@"(?m)^\s*(?:import "+module+@"\b|from "+module+@"\b|"+module+@"\s*=)"))continue;
                    var call=Regex.Match(text,@"(?m)^( +)return "+module+@"\.\w+\(");
                    if(!call.Success || source.Contains(module+".",StringComparison.Ordinal) ||
                       text[..call.Index].Contains(module+".",StringComparison.Ordinal))continue;
                    text=text.Insert(call.Index,call.Groups[1].Value+"import "+module+"\n");
                }
            }
            result.Add(edit with {Text=text});
        }
        return result.ToArray();
    }
}
