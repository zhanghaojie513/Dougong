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

    internal static string StripCodeNoise(string raw)
    {
        var noComment=Regex.Replace(raw,@"'(?:\\.|[^'\\])*'|""(?:\\.|[^""\\])*""|#.*",m=>
            m.Value is "\"\"" or "''" ? "\"\"" : " ");
        return noComment;
    }

    internal static bool TryExtractSignature(IReadOnlyList<string> lines,int start,out int end,out string name,out int indent,out string parameters)
    {
        end=start;
        name="";
        indent=0;
        parameters="";
        var first=StripCodeNoise(lines[start]);
        var open=Regex.Match(first,@"^(?<indent> *)(?:async +)?def +(?<name>[A-Za-z_]\w*)(?:\[[^\]]*\])?\s*\(");
        if(!open.Success)return false;
        name=open.Groups["name"].Value;
        indent=open.Groups["indent"].Length;
        var depth=0;
        var started=false;
        var buffer=new System.Text.StringBuilder();
        var limit=Math.Min(lines.Count,start+24);
        for(int i=start;i<limit;i++)
        {
            var clean=StripCodeNoise(lines[i]);
            var colStart=i==start?open.Index+open.Length-1:0;
            for(int c=colStart;c<clean.Length;c++)
            {
                var ch=clean[c];
                if(ch=='(')
                {
                    if(started)buffer.Append(ch);
                    depth++;
                    started=true;
                }
                else if(ch==')')
                {
                    depth--;
                    if(depth==0)
                    {
                        var tail=clean[(c+1)..];
                        if(tail.Contains(':',StringComparison.Ordinal))
                        {
                            end=i;
                            parameters=buffer.ToString();
                            return true;
                        }
                        for(int k=i+1;k<limit;k++)
                        {
                            if(StripCodeNoise(lines[k]).Contains(':',StringComparison.Ordinal))
                            {
                                end=k;
                                parameters=buffer.ToString();
                                return true;
                            }
                        }
                        return false;
                    }
                    buffer.Append(ch);
                }
                else if(started && depth>0)
                {
                    buffer.Append(ch);
                }
            }
            if(started && depth>0)buffer.Append(' ');
        }
        return false;
    }

    internal static string[] SplitTopLevelParameters(string parameters)
    {
        var result=new List<string>();
        var current=new System.Text.StringBuilder();
        int bracket=0,paren=0,brace=0;
        foreach(var ch in parameters)
        {
            if(ch=='[')bracket++;
            else if(ch==']' && bracket>0)bracket--;
            else if(ch=='(')paren++;
            else if(ch==')' && paren>0)paren--;
            else if(ch=='{')brace++;
            else if(ch=='}' && brace>0)brace--;
            else if(ch==',' && bracket==0 && paren==0 && brace==0)
            {
                var item=current.ToString().Trim();
                if(item.Length>0)result.Add(item);
                current.Clear();
                continue;
            }
            current.Append(ch);
        }
        var last=current.ToString().Trim();
        if(last.Length>0)result.Add(last);
        return [..result];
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
        var iterated=new HashSet<string>();
        int? bodyIndent=null;
        var topFallthroughMatches=false;
        var inAssert=false;
        var assertDepth=0;

        bool DeclarationMatched()=>iterated.Count>0 && !topFallthroughMatches;
        string Advice()=>$"Check the {Kind} input before the dependent operation. The witnessed outcome was {Effect}. Preserve valid inputs.";

        for(int idx=0;idx<source.Count;idx++)
        {
            var line=StripCodeNoise(source[idx]);
            if(Regex.IsMatch(line,@"^ *(?:async +)?(?:def|class)\b"))
            {
                if(DeclarationMatched())return Advice();
                args.Clear();
                guarded.Clear();
                iterated.Clear();
                bodyIndent=null;
                topFallthroughMatches=false;
                inAssert=false;
                assertDepth=0;
                if(TryExtractSignature(source,idx,out var sigEnd,out _,out _,out var rawParams))
                {
                    foreach(var part in SplitTopLevelParameters(rawParams))
                    {
                        if(part is "" or "/" or "*" || part.StartsWith('*'))continue;
                        var id=Regex.Match(part,@"^([A-Za-z_]\w*)").Groups[1].Value;
                        if(id.Length>0 && id is not ("self" or "cls"))args.Add(id);
                    }
                    idx=sigEnd;
                }
                continue;
            }
            if(args.Count==0)continue;
            var trimmed=line.Trim();
            if(trimmed.Length==0)continue;
            var lineIndent=line.Length-line.TrimStart().Length;
            bodyIndent??=lineIndent;
            if(lineIndent==bodyIndent && trimmed==Effect)
                topFallthroughMatches=true;

            var startsAssert=Regex.IsMatch(line,@"^ *assert\b");
            if(startsAssert)
            {
                inAssert=true;
                assertDepth=0;
            }
            var checkingAssert=inAssert;
            if(inAssert)
            {
                foreach(var ch in line)
                {
                    if(ch=='(')assertDepth++;
                    else if(ch==')' && assertDepth>0)assertDepth--;
                }
                if(assertDepth==0 && !trimmed.EndsWith('\\'))inAssert=false;
            }

            foreach(var arg in args)
            {
                var name=@"(?<!\.)\b"+Regex.Escape(arg)+@"\b";
                // Only explicit contract guards mark an argument guarded.
                // assert raises AssertionError and unsafe indexing inside an if condition is not a guard.
                var isGuarded=Kind=="empty"
                    ? Regex.IsMatch(line,
                        $@"^ *(?:if|elif)\b[^:\n]*(?:\bnot +{name}|len\(\s*{name}\s*\)\s*(?:==\s*0|<=\s*0|<\s*1|!=\s*0|>\s*0)|{name}\s*(?:==|!=)\s*(?:\[\]|\(\)|""""|None\b))|^ *(?:if|elif) +{name}\s*(?:and\b|or\b|:)")
                    : Regex.IsMatch(line,
                        $@"^ *(?:if|elif)\b[^:\n]*(?:{name}\s*(?:<|<=|>|>=)\s*0\b|0\s*(?:>|>=|<|<=)\s*{name})");
                if(isGuarded)guarded.Add(arg);
                if(guarded.Contains(arg))continue;

                if(Kind=="empty")
                {
                    var directRisk=
                        name+@"\s*\[[^:\]\n]+\]"
                        +@"|\b(?:min|max|next)\s*\(\s*(?:iter\s*\(\s*)?"+name+@"\s*(?:\)|,)"
                        +@"|"+name+@"\s*\.\s*pop\s*\(";
                    if(Regex.IsMatch(line,directRisk))return Advice();
                    var iterRisk=
                        @"\bfor\b[^:\n]+\bin\s+(?:(?:enumerate|reversed|iter)\s*\(\s*)?"+name+@"\b"
                        +@"|\benumerate\s*\(\s*"+name+@"\b";
                    if(Regex.IsMatch(line,iterRisk))iterated.Add(arg);
                }
                else
                {
                    var risk=@"(?:\b(?:range|bytes|bytearray)\(\s*(?:-?\d+\s*,\s*)?"+name
                        +@"|"+name+@"\s*(?:[+*/%&|^]|<<|>>)|[\w\]\)]\s*\*\s*"+name
                        +@"|\brange\(\s*\w+\s*,\s*"+name+@"\s*[,\)])";
                    if(Regex.IsMatch(line,risk))return Advice();
                    if(checkingAssert && Effect.StartsWith("raise ",StringComparison.Ordinal) &&
                       Regex.IsMatch(line,$@"(?:{name}\s*(?:>|>=)\s*0\b|0\s*(?:<|<=)\s*{name})"))
                        return Advice();
                }
            }
        }
        return DeclarationMatched()?Advice():null;
    }
}
