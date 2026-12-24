using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Check total-order equivalence when a Python comparison is lowered to strict less-than.
/// Only reconcile the exact same two simple operands in the exact same surrounding expression.</summary>
internal static class RepositoryComparison
{
    private const string Operand=@"[a-zA-Z_]\w*(?:\[(?:\w+)(?: [+-] \d+)?\])?";
    private static readonly Regex Comparison=new(
        @"(?<prefix>^\s*(?:if|elif|while) |\b(?:and|or) |\()(?<left>"+Operand+@") (?<op><=|>=|>) (?<right>"+Operand+@")(?=[:)]| (?:and|or) |$)",
        RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));

    // Propagate only a witnessed strict comparison rewrite along explicit
    // first-argument forwarding edges. Never widen the file or visible rows.
    internal static RepositoryRange[] Complete(List<(string Path,int Line,string Text)> rows,RepositoryRange[] edits,HashSet<(string Path,int Line)> requested)
    {
        var result=edits.ToList();
        foreach(var group in rows.Where(r=>r.Path.EndsWith(".py",StringComparison.Ordinal)).GroupBy(r=>r.Path))
        {
            var defs=group.Where(r=>r.Text.StartsWith("def ",StringComparison.Ordinal)).OrderBy(r=>r.Line).ToArray();
            foreach(var d in defs)
            {
                var m=Regex.Match(d.Text,@"^def (\w+)(?:\[[^\]]+\])?\((\w+)\b");
                if(!m.Success)continue;
                var name=m.Groups[1].Value;
                var arg=m.Groups[2].Value;
                bool Forwarded((string Path,int Line,string Text) call)
                {
                    if(!Regex.IsMatch(call.Text,@"^\s+"+name+@"\("+arg+@"\s*[,)]"))return false;
                    var parent=defs.LastOrDefault(x=>x.Line<call.Line);
                    if(parent.Text==null || !Regex.IsMatch(parent.Text,@"^def \w+\($|^def \w+\("+arg+@"\b"))return false;
                    return group.Any(r=>r.Line>parent.Line && r.Line<call.Line && r.Text.Contains(arg+"[",StringComparison.Ordinal) &&
                        Comparison.IsMatch(r.Text) && edits.Any(e=>e.Path==r.Path && e.Start==r.Line && e.End==r.Line && e.Text.Contains(" < ",StringComparison.Ordinal)));
                }
                // A sibling entry point explicitly requested by the issue may have the
                // same array parameter and predicate with a different loop variable.
                var sibling=requested.Contains((d.Path,d.Line)) && group.Any(r=>
                    edits.Any(e=>e.Path==r.Path && e.Start==r.Line && e.End==r.Line && e.Text.Contains(" < ",StringComparison.Ordinal)) &&
                    Comparison.Matches(r.Text).Any(c=>c.Groups["left"].Value.StartsWith(arg+"[",StringComparison.Ordinal)
                        && c.Groups["right"].Value.StartsWith(arg+"[",StringComparison.Ordinal)));
                if(!sibling && !group.Any(Forwarded))continue;
                var end=defs.Where(x=>x.Line>d.Line).Select(x=>x.Line).DefaultIfEmpty(int.MaxValue).Min();
                foreach(var row in group.Where(r=>r.Line>d.Line && r.Line<end))
                {
                    if(result.Any(e=>e.Path==row.Path && e.Start<=row.Line && row.Line<=e.End))continue;
                    if(!Regex.IsMatch(row.Text,@"^\s+(?:if|elif|while) ") || !row.Text.EndsWith(':'))continue;
                    var replacement=Comparison.Replace(row.Text,match=>{
                        var a=match.Groups["left"].Value;
                        var b=match.Groups["right"].Value;
                        if(!a.StartsWith(arg+"[",StringComparison.Ordinal) || !b.StartsWith(arg+"[",StringComparison.Ordinal))return match.Value;
                        var op=match.Groups["op"].Value;
                        var less=op==">="?a+" < "+b:b+" < "+a;
                        return match.Groups["prefix"].Value+(op==">"?less:"not ("+less+")");
                    });
                    if(replacement!=row.Text)result.Add(new(row.Path,row.Line,row.Line,replacement));
                }
            }
        }
        return result.ToArray();
    }

    // Preserve the strictly ordered branch when migrating an inline conditional to
    // a signed comparator. Require the same operands, alternatives and a local sign witness.
    internal static string PreserveDirection(string original,string proposed)
    {
        var conditional=Regex.Match(original,@"\breturn (\w+) ([<>]) (\w+) \? \1 : \3;");
        if(!conditional.Success)return proposed;
        var x=conditional.Groups[1].Value;
        var y=conditional.Groups[3].Value;
        var op=conditional.Groups[2].Value;
        var call=Regex.Match(proposed,@"(?<!function )\b(\w+)\("+y+", "+x+@"\)");
        if(!call.Success || x==y)return proposed;
        var name=call.Groups[1].Value;
        var definition=Regex.Match(proposed,@"\bfunction "+name+@"\((\w+), (\w+)\) \{([^{}]*|[^{}]*\{[^{}]*\}[^{}]*)\}");
        if(!definition.Success)return proposed;
        var witness="return "+definition.Groups[1].Value+" < "+definition.Groups[2].Value+" ? -1 : 1;";
        if(!definition.Groups[3].Value.Contains(witness,StringComparison.Ordinal))return proposed;
        var receiver=call.Value;
        var local=Regex.Match(proposed,@"\b(?:var|let|const) (\w+) = "+Regex.Escape(receiver)+";");
        if(local.Success)receiver=local.Groups[1].Value;
        string Branch(string relation)=>$"return {receiver} {relation} 0 ? {x} : {y};";
        var branch=Branch(op);
        var index=proposed.IndexOf(branch,StringComparison.Ordinal);
        if(index<0 || index>=definition.Index || index!=proposed.LastIndexOf(branch,StringComparison.Ordinal))return proposed;
        return proposed.Replace(branch,Branch(op=="<"?">":"<"),StringComparison.Ordinal);
    }

    internal static string Reconcile(string source,string proposal)
    {
        var text=proposal.Split('\n');
        var pieces=new List<string>();
        int offset=0,consumed=0;
        foreach(Match match in Comparison.Matches(source))
        {
            var before=source[offset..match.Groups["left"].Index];
            var left=match.Groups["left"].Value;
            var right=match.Groups["right"].Value;
            if(left==right || !text[0].AsSpan(consumed).StartsWith(before,StringComparison.Ordinal))return proposal;
            consumed+=before.Length;
            pieces.Add(before);
            var op=match.Groups["op"].Value;
            var less=op==">="?left+" < "+right:right+" < "+left;
            var expected=op==">"?less:"not ("+less+")";
            var options=new[]{left+" < "+right,right+" < "+left}.SelectMany(c=>new[]{c,"not "+c,"not ("+c+")"});
            var rest=text[0][consumed..];
            var found=options.FirstOrDefault(o=>rest.StartsWith(o,StringComparison.Ordinal));
            if(found==null)return proposal;
            pieces.Add(expected);
            consumed+=found.Length;
            offset=match.Index+match.Length;
        }
        if(offset==0 || source[offset..]!=text[0][consumed..])return proposal;
        text[0]=string.Concat(pieces)+source[offset..];
        return string.Join("\n",text);
    }
}
