using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Transfer a witnessed distinction between absence and a false truth value.
/// Source localization is independent of history and therefore identical across arms.</summary>
internal static class RepositoryPresence
{
    private const string Operand=@"(?:self\.)?[A-Za-z_]\w*";
    private static readonly Regex Guard=new($@"^ +if (?<arg>{Operand}):\s*$");
    private static readonly Regex Request=new(
        @"\b(?:must|should)\b[^.!?;]*\b(?:even (?:if|when)|including|despite)\b[^.!?;]*\bfals(?:y|ey)\b",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    internal static bool Requested(string issue)=>Request.IsMatch(issue) &&
        Regex.IsMatch(issue,@"(?i)\bonly None (?:means|indicates|represents|denotes)\b") &&
        !Regex.IsMatch(issue,@"(?i)\b(?:never|not|except|unless|avoid|ignore|discard|skip|drop|reject|without|instead)\b");

    internal static bool Witness(string change)
    {
        var rows=change.ReplaceLineEndings("\n").Split('\n');
        var changes=Enumerable.Range(0,rows.Length).Where(i=>
            (rows[i].StartsWith('+') || rows[i].StartsWith('-')) &&
            !rows[i].StartsWith("+++ ",StringComparison.Ordinal) && !rows[i].StartsWith("--- ",StringComparison.Ordinal)).ToArray();
        if(changes.Length is not (2 or 3))return false;
        var i=changes[0];
        if(changes[1]!=i+1 || !rows[i].StartsWith('-'))return false;
        var guard=rows[i][1..];
        var match=Guard.Match(guard);
        if(!match.Success || rows[i+1]!="+"+guard.TrimEnd()[..^1]+" is not None:")return false;
        if(changes.Length==2)return true;
        // Some line replacements restate the unchanged return. It must be the
        // same unconditional return immediately in context. Never replay it.
        var expected=new string(' ',guard.Length-guard.TrimStart().Length+4)+"return "+match.Groups["arg"].Value;
        return changes[2]==i+2 && i+3<rows.Length && rows[i+2]=="+"+expected && rows[i+3]==" "+expected;
    }

    internal static string? Role(string issue,string line)
    {
        var match=Guard.Match(line);
        if(!match.Success)return null;
        var arg=match.Groups["arg"].Value;
        var parts=arg.Split('.').Last().Trim('_').Split('_');
        var words=Regex.Matches(issue.Split('.')[0],@"[a-zA-Z]+").Select(m=>m.Value.ToLowerInvariant()).ToArray();
        if(parts.Length==1 && parts[0] is "value" or "input" or "empty" or "falsy" or "result" or "data")return null;
        if(parts.Any(p=>p.Length<3 || p is "self" or "cls" or "none" or "True" or "False"))return null;
        for(int i=0;i+parts.Length<=words.Length;i++)
            if(parts.Select((p,j)=>words[i+j]==p || parts.Length>1 && p.Length>=3 &&
                words[i+j].StartsWith(p,StringComparison.Ordinal)).All(x=>x))return arg;
        return null;
    }

    internal static RepositoryStrategy? Bind(string issue,RepositoryUpstream.Site site,string[] lines,
        IReadOnlyList<(string Path,int Line,string Text)> rows)
    {
        if(!Requested(issue) || !site.Path.EndsWith(".py",StringComparison.Ordinal))return null;
        var span=RepositoryEditBoundary.ComputeSpan(site,string.Join("\n",lines));
        string? quote=null;
        RepositoryStrategy? found=null;
        for(int i=site.Line;i<span.EndLine;i++)
        {
            var inside=quote!=null;
            RepositoryInvariant.AdvancePythonTripleQuote(lines[i],ref quote);
            if(inside || quote!=null)continue;
            var arg=Role(issue,lines[i]);
            if(arg==null)
            {
                // Local result aliases need a matching operation in the request
                // and an immediately preceding assignment in the same suite.
                var guard=Guard.Match(lines[i]);
                if(!guard.Success || i==0)continue;
                arg=guard.Groups["arg"].Value;
                var indent=lines[i][..(lines[i].Length-lines[i].TrimStart().Length)];
                var call=Regex.Match(lines[i-1],$@"^{indent}{Regex.Escape(arg)} = (?:self\.)?(\w+)\([^()]*\)\s*$");
                if(!call.Success || !Regex.IsMatch(issue,$@"\b{Regex.Escape(call.Groups[1].Value)} result\b",RegexOptions.IgnoreCase))continue;
            }
            // The producer already collapsed a missing value to a falsy default.
            // Altering its consumer alone could break the missing-value case.
            if(lines.Skip(site.Line).Take(span.EndLine-site.Line).Any(l=>Regex.IsMatch(l,
                $@"^\s*{Regex.Escape(arg)}\s*=\s*(?:\(\)|\[\]|\{{\}}|False|0|''|"""")\s+if\b")))return null;
            if(found!=null || !rows.Any(r=>r.Path==site.Path && r.Line==i+1))return null;
            // A lone rewrite cannot fix a chain of coupled truth tests.
            if(lines.Skip(site.Line).Take(span.EndLine-site.Line).Any(l=>l!=lines[i] &&
               Regex.IsMatch(RepositoryInvariant.StripCodeNoise(l),$@"\b(?:if|elif|while|not|and|or)\s+{Regex.Escape(arg)}\s*(?:[:)]|\b(?:and|or|else)\b)")))return null;
            found=new($"Distinguish an absent {arg} from a supplied falsy value.","presence",i+1,
                [$"if {arg} is not None:"],"Check missing, falsy and truthy inputs separately.");
        }
        return found;
    }
}
