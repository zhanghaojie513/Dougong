using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>
/// A suggestion, never an edit. Rebuild a small, closed guard vocabulary from a
/// witnessed change and one visible function. Do not copy historical identifiers,
/// messages, expressions or arbitrary source into a target.
/// </summary>
internal sealed record RepositoryStrategy(string Advice,string Kind,int Anchor,string[] Lines,string Verification)
{
    private static readonly Regex Signature=new(
        @"^(?<indent> *)(?:async +)?def +(?<name>[A-Za-z_]\w*)\((?<parameters>[^()]*)\) *(?:->[^:]+)?: *$");
    private static readonly Regex Boundary=new(@"^ *(?:(?:async +)?def\b|class\b|@)");
    private static readonly Regex Text=new("""'(?:\\.|[^'\\])*'|"(?:\\.|[^"\\])*"|#.*""");
    private static readonly Regex Effect=new(@"^(?:raise (?:ValueError|TypeError)|return (?:None|\[\]|-?(?:0|[1-9][0-9]{0,17})))$");

    // Extract() can classify a broader advisory change. Concrete lines require
    // an independent guard (not elif), a real suite and an unambiguous action.
    private static bool Standalone(string diff,RepositoryInvariant contract)
    {
        var condition=contract.Kind=="empty"?@"not [A-Za-z_]\w*":@"[A-Za-z_]\w* < 0";
        var guards=Regex.Matches(diff.ReplaceLineEndings("\n"),
            $@"(?m)^\+( +)(?:if|elif) {condition}: *\n\+\1 +([^\n]+)$");
        if(guards.Count!=1 || !guards[0].Value.TrimStart('+',' ').StartsWith("if ",StringComparison.Ordinal))
            return false;
        var action=guards[0].Groups[2].Value.Trim();
        if(action==contract.Effect)return true;
        if(!contract.Effect.StartsWith("raise ",StringComparison.Ordinal))return false;
        // Drop a historical message only when it is a plain literal, never a call.
        return Text.Replace(action,"").Replace(" ",String.Empty,StringComparison.Ordinal)==
            contract.Effect.Replace(" ",String.Empty,StringComparison.Ordinal)+"()";
    }

    internal static RepositoryStrategy? Bind(RepositoryLesson lesson,string issue,RepositoryUpstream.Site site,
        IReadOnlyList<(string Path,int Line,string Text)> rows)
    {
        if(!site.Path.EndsWith(".py",StringComparison.Ordinal) ||
           !lesson.Before.Any(x=>x) || !lesson.Before.Any(x=>!x) ||
           lesson.Before.Length!=lesson.After.Length || !lesson.After.All(x=>x))return null;
        var contract=RepositoryInvariant.Extract(lesson.Change);
        if(contract is not {Kind:"negative" or "empty"} || !Effect.IsMatch(contract.Effect) ||
           !Standalone(lesson.Change,contract))return null;

        var start=Enumerable.Range(0,rows.Count).FirstOrDefault(i=>rows[i].Path==site.Path && rows[i].Line==site.Line,-1);
        if(start<0)return null;
        var header=Signature.Match(rows[start].Text);
        if(!header.Success || header.Groups["name"].Value!=site.Name)return null;
        var indent=header.Groups["indent"].Length;
        var body=rows.Skip(start+1).TakeWhile(r=>r.Path==site.Path && r.Line>site.Line &&
            r.Text.Length>indent && r.Text[indent]==' ' && !Boundary.IsMatch(r.Text))
            .Where(r=>!string.IsNullOrWhiteSpace(r.Text) && !r.Text.TrimStart().StartsWith('#')).ToArray();
        if(body.Length==0)return null;
        var executable=body.Select(r=>Text.Replace(r.Text," ")).ToArray();
        if(executable.Any(l=>Regex.IsMatch(l,@"\byield\b")) ||
           Regex.IsMatch(executable[0],@"^ *(?:else|elif|except|finally|case)\b"))return null;

        // Reuse the retrieval layer's condition, outcome, argument and operation
        // tests. Isolating one formal at a time makes ambiguous consumers visible.
        issue=RepositoryInvariant.NormalizeCondition(issue);
        var args=new List<string>();
        foreach(var part in header.Groups["parameters"].Value.Split(',',StringSplitOptions.TrimEntries))
        {
            if(part is "" or "/" or "*")continue;
            // Variadic containers are never scalar guard operands. Keep parsing
            // the keyword-only parameters that follow a positional collector.
            var collector=Regex.Match(part,@"^\*{1,2}([A-Za-z_]\w*)$");
            if(collector.Success)
            {
                if(Regex.IsMatch(issue,$@"\b{contract.Kind} +{collector.Groups[1].Value}\b",RegexOptions.IgnoreCase))
                    return null;
                continue;
            }
            var param=Regex.Match(part,@"^(?<id>[A-Za-z_][A-Za-z_0-9]*) *(?:: *[\w.\[\] |]+)?(?:= *[^,]+)?$");
            if(!param.Success)return null;
            var name=param.Groups["id"].Value;
            if(name is "self" or "cls")continue;
            args.Add(name);
        }
        var named=args.Where(a=>Regex.IsMatch(issue,$@"\b{contract.Kind} +{a}\b",RegexOptions.IgnoreCase)).ToArray();
        if(named.Length>1)return null;
        string? selected=null;
        foreach(var arg in args)
        {
            if(named.Length==1 && named[0]!=arg)continue;
            var source=executable.Prepend($"def subject({arg}):").ToArray();
            if(contract.Bind(issue,source)==null)continue;
            if(selected!=null || executable.Any(line=>Regex.IsMatch(line,
                $@"^ *{arg} *(?::[^=]+)?=(?!=)|\.\s*{arg}\b|\b{arg} +(?:and|or)\b|\bif +{arg} +else\b")))
                return null;
            selected=arg;
        }
        if(selected==null)return null;
        // A named parameter in the request must agree with the risky operand.
        if(args.Any(a=>a!=selected && Regex.IsMatch(issue,$@"\b{contract.Kind} +{a}\b",RegexOptions.IgnoreCase)))
            return null;
        var negative=contract.Kind=="negative";
        var test=negative?$"{selected} < 0":$"not {selected}";
        var action=contract.Effect.StartsWith("raise ",StringComparison.Ordinal)?contract.Effect+"()":contract.Effect;
        var controls=negative?"zero and a positive value":"a singleton and a nonempty sequence";
        return new($"Check {selected} at function entry before the dependent operation.",contract.Kind,
            body[0].Line,[$"if {test}:",$"    {action}"],
            $"Verify {contract.Effect} for {contract.Kind} {selected}. Compare {controls} against the original behavior.");
    }
}
