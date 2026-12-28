using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Conservative, advisory contracts inferred from witnessed executable deltas.
/// A recognized contract with unmet preconditions vetoes the fuzzy matcher.</summary>
internal sealed record RepositoryInvariant(string Kind,string Effect)
{
    internal static RepositoryInvariant? Extract(string diff)
    {
        var lines=diff.ReplaceLineEndings("\n").Split('\n');
        var added=string.Join("\n",lines.Select(l=>l.StartsWith('+') && !l.StartsWith("+++")
            ?l[1..].TrimEnd():""));
        // Recognize guards even when the patch only inserts statements.
        var guard=Regex.Match(added,@"(?m)^ *(?:if|elif) (?<test>not [a-zA-Z_]\w*|[a-zA-Z_]\w* < 0):\n +(?<effect>raise \w+Error\b|return (?:\[\]|None|-?\d+)$)");
        if(guard.Success)
            return new(guard.Groups["test"].Value.StartsWith("not ")?"empty":"negative",guard.Groups["effect"].Value);
        // The same two operands must change order in one replacement.
        const string operand=@"\w+(?:\[[^\]\n]+\])?";
        var comparison=Regex.Match(diff.ReplaceLineEndings("\n"),
            $@"(?m)^- +(?:if|while|elif) .*?({operand}) > ({operand}):\n\+ +(?:if|while|elif) .*?\2 < \1:");
        if(comparison.Success)return new("ordering","strict less-than");
        return null;
    }

    internal static string NormalizeCondition(string text)
    {
        const RegexOptions options=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
        text=Regex.Replace(text,@"\b(?:below zero|less than zero)\b","negative",options);
        return Regex.Replace(text,@"\b(?:zero[- ]length|of length zero)\b","empty",options);
    }

    internal string? Bind(string problem,IReadOnlyList<string> source)
    {
        bool Wants(string pattern)=>Regex.IsMatch(problem,pattern,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        if(Kind=="ordering")
        {
            if(!Wants(@"\b(?:only|strict)\b.*(?:less.than|<|__lt__)") ||
               Wants(@"\b(?:descending|greater.than only)\b"))return null;
            if(source.Any(l=>Regex.IsMatch(l,@"^ *(?:if|elif|while) .*\w+\[[^\]]+\] *(?:<=|>=|>) *[a-zA-Z_]")))
                return "Use strict less-than on the elements. For stable ordering, select the left item unless the right is strictly smaller.";
            return null;
        }
        // Mask the opposite domain locally. Its preservation clause must not veto
        // a separately stated, affirmative requirement for this input domain.
        problem=Regex.Replace(NormalizeCondition(problem),@"\b(?:not|never|non)[ -]+(?:negative|empty)\b",
            "opposite-domain",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        var predicate=Kind=="empty"?@"\bempty\b":@"\bnegative\b";
        if(!Wants(predicate) || Wants(predicate+@"[^,.;!?\n]*?\b(?:is|are|be) (?:allowed|accepted|supported|permitted)\b") || Wants(@"\b(?:allow|accept|support|ignore|permit)\w* (?:an? )?"+predicate) ||
           Wants(@"\b(?:never|not|avoid) (?:throw|raise|return)\b"))return null;
        var effect=Effect.Split(' ')[1];
        if(Effect.StartsWith("raise"))
        {
            if(!Wants(@"\b(?:raise|throw|reject)\w*\b[^.\n]*\b"+effect+@"\b"))return null;
        }
        else if(!Wants(@"\breturn\w*\s+"+Regex.Escape(effect)+@"(?![\w\[]|\.\w)"))return null;

        // A condition and its required outcome must belong to the same clause.
        var action=Effect.StartsWith("raise")?@"\b(?:raise|throw|reject)\w*\b[^.;]*\b"+effect+@"\b":
            @"\breturn\w*\s+"+Regex.Escape(effect)+@"(?![\w\[]|\.\w)";
        if(!Regex.Split(problem,@"[.;!?\n]|\b(?:but|whereas|instead)\b",RegexOptions.IgnoreCase)
            .Any(c=>Regex.IsMatch(c,predicate,RegexOptions.IgnoreCase) &&
                Regex.IsMatch(c,action,RegexOptions.IgnoreCase)))return null;

        // Track arguments and existing checks within each declaration, never across helpers.
        var args=new HashSet<string>();
        var guarded=new HashSet<string>();
        foreach(var raw in source)
        {
            var line=Regex.Replace(raw, """'(?:\\.|[^'\\])*'|"(?:\\.|[^"\\])*"|#.*""", " ");
            var header=Regex.Match(line,@"^ *(?:async )?def \w+\(([^)]*)\)");
            if(Regex.IsMatch(line,@"^ *(?:async )?(?:def|class)\b"))args.Clear();
            if(header.Success)
            {
                args=header.Groups[1].Value.Split(',').Select(a=>Regex.Match(a.Trim(),@"^\w+").Value)
                    .Where(a=>a.Length>0).ToHashSet();
                guarded.Clear();
                continue;
            }
            foreach(var arg in args)
            {
                var name=@"\b"+Regex.Escape(arg)+@"\b";
                if(Regex.IsMatch(line,@"^ *(?:if|elif|assert) .*"+name))guarded.Add(arg);
                if(guarded.Contains(arg))continue;
                var risk=Kind=="empty"?name+@"\s*\[\s*-?\d+\s*\]":
                    @"(?:\b(?:range|bytes|bytearray)\(\s*(?:-?\d+\s*,\s*)?"+name+@"|"+name+@"\s*(?:[+*/%&|^]|<<|>>)|[\w\]\)]\s*\*\s*"+name+@"|\brange\(\s*\w+\s*,\s*"+name+@"\s*[,\)])";
                if(Regex.IsMatch(line,risk))
                    return $"Check the {Kind} input before the dependent operation. The witnessed outcome was {Effect}. Preserve valid inputs.";
            }
        }
        return null;
    }
}
