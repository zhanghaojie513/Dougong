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
            m.Value.StartsWith('#') ? " " : m.Value is "\"\"" or "''" ? "\"\"" : "_");
        return noComment;
    }

    /// <summary>Strip # comments outside quotes while preserving string literals (e.g. PEP 484 forward refs).</summary>
    private static string StripCommentOnly(string raw)
    {
        char quote='\0';
        for(int i=0;i<raw.Length;i++)
        {
            var ch=raw[i];
            if(quote!='\0')
            {
                if(ch=='\\'){i++;continue;}
                if(ch==quote)quote='\0';
                continue;
            }
            if(ch is '\'' or '"'){quote=ch;continue;}
            if(ch=='#')return raw[..i];
        }
        return raw;
    }

    internal static int LeadingIndent(string text)
    {
        int width=0;
        for(int i=0;i<text.Length;i++)
        {
            if(text[i]==' ')width++;
            else if(text[i]=='\t')width+=4;
            else break;
        }
        return width;
    }

    internal static bool TryExtractSignature(IReadOnlyList<string> lines,int start,out int end,out string name,out int indent,out string parameters)
    {
        end=start;
        name="";
        indent=0;
        parameters="";
        var first=StripCommentOnly(lines[start]);
        var open=Regex.Match(first,@"^(?<indent>[ \t]*)(?:async[ \t]+)?def[ \t]+(?<name>[A-Za-z_]\w*)");
        if(!open.Success)return false;
        name=open.Groups["name"].Value;
        indent=LeadingIndent(open.Groups["indent"].Value);
        var pos=open.Index+open.Length;
        while(pos<first.Length && char.IsWhiteSpace(first[pos]))pos++;
        // Advance past optional balanced PEP 695 generic type parameter list, including nested brackets.
        if(pos<first.Length && first[pos]=='[')
        {
            var bDepth=0;
            char q='\0';
            while(pos<first.Length)
            {
                var ch=first[pos++];
                if(q!='\0'){if(ch=='\\'){pos++;continue;}if(ch==q)q='\0';continue;}
                if(ch is '\'' or '"'){q=ch;continue;}
                if(ch=='[')bDepth++;
                else if(ch==']'){bDepth--;if(bDepth==0)break;}
            }
            if(bDepth!=0)return false;
            while(pos<first.Length && char.IsWhiteSpace(first[pos]))pos++;
        }
        if(pos>=first.Length || first[pos]!='(')return false;

        var depth=0;
        var started=false;
        var buffer=new System.Text.StringBuilder();
        var limit=Math.Min(lines.Count,start+24);
        for(int i=start;i<limit;i++)
        {
            var clean=StripCommentOnly(lines[i]);
            var colStart=i==start?pos:0;
            char quote='\0';
            for(int c=colStart;c<clean.Length;c++)
            {
                var ch=clean[c];
                if(quote!='\0')
                {
                    if(started && depth>0)buffer.Append(ch);
                    if(ch=='\\' && c+1<clean.Length)
                    {
                        c++;
                        if(started && depth>0)buffer.Append(clean[c]);
                        continue;
                    }
                    if(ch==quote)quote='\0';
                    continue;
                }
                if(ch is '\'' or '"')
                {
                    quote=ch;
                    if(started && depth>0)buffer.Append(ch);
                    continue;
                }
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
                            if(StripCommentOnly(lines[k]).Contains(':',StringComparison.Ordinal))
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
        char quote='\0';
        for(int i=0;i<parameters.Length;i++)
        {
            var ch=parameters[i];
            if(quote!='\0')
            {
                current.Append(ch);
                if(ch=='\\' && i+1<parameters.Length){current.Append(parameters[++i]);continue;}
                if(ch==quote)quote='\0';
                continue;
            }
            if(ch is '\'' or '"'){quote=ch;current.Append(ch);continue;}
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

    internal static bool TrySkipClassHeader(IReadOnlyList<string> lines,int start,out int end,out int indent)
    {
        end=start;
        indent=0;
        var first=StripCommentOnly(lines[start]);
        var open=Regex.Match(first,@"^(?<indent>[ \t]*)class[ \t]+[A-Za-z_]\w*");
        if(!open.Success)return false;
        indent=LeadingIndent(open.Groups["indent"].Value);
        int depth=0;
        var limit=Math.Min(lines.Count,start+24);
        for(int i=start;i<limit;i++)
        {
            var clean=StripCommentOnly(lines[i]);
            char quote='\0';
            for(int c=i==start?open.Index+open.Length:0;c<clean.Length;c++)
            {
                var ch=clean[c];
                if(quote!='\0')
                {
                    if(ch=='\\' && c+1<clean.Length){c++;continue;}
                    if(ch==quote)quote='\0';
                    continue;
                }
                if(ch is '\'' or '"'){quote=ch;continue;}
                if(ch is '(' or '[')depth++;
                else if(ch is ')' or ']' && depth>0)depth--;
                else if(ch==':' && depth==0)
                {
                    end=i;
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>Advance Python triple-quoted string state across any raw line, handling escapes, single-line quotes, and # comments.</summary>
    internal static void AdvancePythonTripleQuote(string raw,ref string? tripleQuote)
    {
        char single='\0';
        for(int i=0;i<raw.Length;i++)
        {
            if(tripleQuote!=null)
            {
                if(raw[i]=='\\' && i+1<raw.Length){i++;continue;}
                if(i+2<raw.Length && raw[i]==tripleQuote[0] && raw[i+1]==tripleQuote[1] && raw[i+2]==tripleQuote[2])
                {
                    tripleQuote=null;
                    i+=2;
                }
                continue;
            }
            var ch=raw[i];
            if(single!='\0')
            {
                if(ch=='\\' && i+1<raw.Length){i++;continue;}
                if(ch==single)single='\0';
                continue;
            }
            if(ch=='#')break;
            if(ch is '"' or '\'')
            {
                if(i+2<raw.Length && raw[i+1]==ch && raw[i+2]==ch)
                {
                    tripleQuote=ch=='"'?"\"\"\"":"'''";
                    i+=2;
                }
                else
                {
                    single=ch;
                }
            }
        }
    }

    /// <summary>Advance multiline triple-quoted docstring state across a raw Python line; returns true if the line is non-executable docstring content.</summary>
    internal static bool ConsumeTripleQuoteDocstring(string raw,ref string? tripleQuote)
    {
        var trimmed=raw.Trim();
        if(tripleQuote!=null)
        {
            var closeIdx=raw.IndexOf(tripleQuote,StringComparison.Ordinal);
            if(closeIdx>=0)
            {
                var rest=raw[(closeIdx+3)..];
                tripleQuote=null;
                // Handle rare second opening delimiter on the same closing line.
                var nextTriple=rest.IndexOf("\"\"\"",StringComparison.Ordinal) is var d && d>=0 ? ("\"\"\"",d)
                    : rest.IndexOf("'''",StringComparison.Ordinal) is var s && s>=0 ? ("'''",s) : (null,-1);
                if(nextTriple.Item1!=null && Regex.Matches(rest,Regex.Escape(nextTriple.Item1)).Count%2==1)
                    tripleQuote=nextTriple.Item1;
            }
            return true;
        }
        foreach(var quote in new[]{"\"\"\"","'''"})
        {
            if(trimmed.StartsWith(quote,StringComparison.Ordinal) ||
               (trimmed.Length>=4 && (trimmed[0] is 'r' or 'R' or 'u' or 'U' or 'f' or 'F') && trimmed[1..].StartsWith(quote,StringComparison.Ordinal)))
            {
                if(Regex.Matches(trimmed,Regex.Escape(quote)).Count%2==1)
                    tripleQuote=quote;
                return true;
            }
        }
        return false;
    }

    private sealed class DeclScope(int defIndent,HashSet<string> args,bool isClass)
    {
        public int DefIndent {get;}=defIndent;
        public HashSet<string> Args {get;}=args;
        public bool IsClass {get;}=isClass;
        public HashSet<string> Guarded {get;}=[];
        public HashSet<string> Iterated {get;}=[];
        public int? BodyIndent {get;set;}
        public bool TopFallthroughMatches {get;set;}
        public bool InAssert {get;set;}
        public int AssertDepth {get;set;}
        public bool Matched()=>Iterated.Count>0 && !TopFallthroughMatches;
    }

    private static readonly Regex ClauseSplit=new(
        @"[.;!?\n]|\b(?:but|whereas)\b|\binstead\b(?!\s+of\b)|\band\s+(?=(?:keep|leav|preserv|do\s+not|without)\w*\b)|,\s*(?=(?:keeping|leaving|preserving|without)\b)|(?<=\b(?:rais|throw|return)\w*\b[^.;!?\n]*)(?:\band\b|,)\s+(?=(?:must|should|shall|will|to)?\s*(?:rais|throw|return)\w*\b)",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    private static readonly Regex DisqualifiedAction=new(
        @"\b(?:never|not|avoid|stop|cease|no\s+longer|without|instead\s+of|don't|doesn't|shouldn't|mustn't|currently|presently|previously|already|wrongly|incorrectly|erroneously|mistakenly)\s+(?:(?:to|be)\s+)?(?:throw|rais|reject|return)\w*\b",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    private static readonly Regex PresentBugDescription=new(
        @"(?<!\b(?:must|should|shall|will|to)\s+)\b(?:raises|throws|rejects|returns)\b[^.;!?\n]*?(?:\binstead\s+of\b|,\s*\bbut\s+(?:should|must)\b)",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    internal static bool IsNumericGuarded(string line,string arg)
    {
        var name=@"(?<!\.)\b"+Regex.Escape(arg)+@"\b";
        var expr=$@"(?:int\(\s*{name}\s*\)|{name})";
        return Regex.IsMatch(line,
            $@"^[ \t]*(?:if|elif)\b[^:\n]*(?:(?:(?<=^[ \t]*(?:if|elif)\s+)|(?<=\b(?:and|or|not)\s+)|(?<=\(\s*)){expr}\s*(?:<|<=|>|>=)\s*0(?![.\d])\b|(?:(?<=^[ \t]*(?:if|elif)\s+)|(?<=\b(?:and|or|not)\s+)|(?<=\(\s*))0(?![.\d])\s*(?:>|>=|<|<=)\s*{expr}(?!\s*[+\-*/%&|^]))");
    }

    internal string[] RequestedClauses(string problem)
    {
        bool Wants(string pattern)=>Regex.IsMatch(problem,pattern,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        // Mask the opposite domain locally. Its preservation clause must not veto
        // a separately stated, affirmative requirement for this input domain.
        problem=Regex.Replace(NormalizeCondition(problem),@"\b(?:not|never|non)[ -]+(?:negative|empty)\b",
            "opposite-domain",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        var predicate=Kind=="empty"?@"\bempty\b":@"\bnegative\b";
        if(!Wants(predicate) || Wants(predicate+@"[^,.;!?\n]*?\b(?:is|are|be) (?:allowed|accepted|supported|permitted)\b") || Wants(@"\b(?:allow|accept|support|ignore|permit)\w* (?:an? )?"+predicate) ||
           Wants(@"\b(?:never|not|avoid) (?:throw|raise|reject|return)\b"))return [];
        var effect=Effect.Split(' ')[1];
        if(Effect.StartsWith("raise"))
        {
            if(!Wants(@"\b(?:raise|throw|reject)\w*\b[^.\n]*\b"+effect+@"\b"))return [];
        }
        else if(!Wants(@"\breturn\w*\s+"+Regex.Escape(effect)+@"(?![\w\[]|\.\w)"))return [];

        // Strip sentences that merely report current buggy behavior ("raises X instead of returning Y" or "raises X, but should return Y").
        var active=string.Join(". ",Regex.Split(problem,@"[.;!?\n]")
            .Where(s=>!PresentBugDescription.IsMatch(s)));

        // A condition and its required outcome must belong to the same clause,
        // without crossing another raise/throw verb, another PascalCase exception, or a negated/current-behavior verb.
        var action=Effect.StartsWith("raise")?@"\b(?:raise|throw|reject)\w*\b(?:(?!\b(?:raise|throw|reject)\w*\b|\bnot\b|(?-i:\b[A-Z]\w*(?:Error|Exception)\b))[^.;])*\b"+effect+@"\b":
            @"\breturn\w*\s+"+Regex.Escape(effect)+@"(?![\w\[]|\.\w)";
        return ClauseSplit.Split(active)
            .Where(c=>Regex.IsMatch(c,predicate,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant) &&
                Regex.IsMatch(c,action,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant) &&
                !DisqualifiedAction.IsMatch(c))
            .ToArray();
    }

    internal bool Requested(string problem)=>RequestedClauses(problem).Length>0;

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
        if(!Requested(problem))return null;

        // Track declaration scopes by indentation so nested helpers neither wipe
        // outer parameters nor leak inner parameters into the enclosing function.
        var scopes=new Stack<DeclScope>();
        string? tripleQuote=null;

        string Advice()=>$"Check the {Kind} input before the dependent operation. The witnessed outcome was {Effect}. Preserve valid inputs.";

        bool PopClosedScopes(int currentIndent)
        {
            while(scopes.Count>0 && currentIndent<=scopes.Peek().DefIndent)
            {
                if(scopes.Pop().Matched())return true;
            }
            return false;
        }

        for(int idx=0;idx<source.Count;idx++)
        {
            var raw=source[idx];
            if(ConsumeTripleQuoteDocstring(raw,ref tripleQuote))continue;
            var line=StripCodeNoise(raw);
            var trimmed=line.Trim();
            if(trimmed.Length==0)continue;
            var lineIndent=LeadingIndent(line);

            if(Regex.IsMatch(line,@"^[ \t]*(?:async[ \t]+)?(?:def|class)\b"))
            {
                if(PopClosedScopes(lineIndent))return Advice();
                var insideDef=scopes.Any(s=>!s.IsClass);
                if(TryExtractSignature(source,idx,out var sigEnd,out _,out var defIndent,out var rawParams))
                {
                    var declArgs=new HashSet<string>();
                    if(!insideDef)
                    {
                        foreach(var part in SplitTopLevelParameters(rawParams))
                        {
                            if(part is "" or "/" or "*" || part.StartsWith('*'))continue;
                            var id=Regex.Match(part,@"^([A-Za-z_]\w*)").Groups[1].Value;
                            if(id.Length>0 && id is not ("self" or "cls"))declArgs.Add(id);
                        }
                    }
                    scopes.Push(new(defIndent,declArgs,isClass:false));
                    idx=sigEnd;
                }
                else if(TrySkipClassHeader(source,idx,out var classEnd,out var classIndent))
                {
                    scopes.Push(new(classIndent,[],isClass:!insideDef));
                    idx=classEnd;
                }
                else
                {
                    scopes.Push(new(lineIndent,[],isClass:false));
                }
                continue;
            }

            if(PopClosedScopes(lineIndent))return Advice();
            if(scopes.Count==0)continue;
            var scope=scopes.Peek();
            if(scope.Args.Count==0)continue;

            scope.BodyIndent??=lineIndent;
            var matchesEffect=Effect.StartsWith("raise ",StringComparison.Ordinal)
                ? Regex.IsMatch(trimmed,$@"^{Regex.Escape(Effect)}(?:\s*\(.*\))?$")
                : trimmed==Effect;
            if(lineIndent==scope.BodyIndent && matchesEffect)
                scope.TopFallthroughMatches=true;

            var startsAssert=Regex.IsMatch(line,@"^[ \t]*assert\b");
            if(startsAssert)
            {
                scope.InAssert=true;
                scope.AssertDepth=0;
            }
            var checkingAssert=scope.InAssert;
            if(scope.InAssert)
            {
                foreach(var ch in line)
                {
                    if(ch is '(' or '[' or '{')scope.AssertDepth++;
                    else if(ch is ')' or ']' or '}' && scope.AssertDepth>0)scope.AssertDepth--;
                }
                if(scope.AssertDepth==0 && !trimmed.EndsWith('\\'))scope.InAssert=false;
            }

            foreach(var arg in scope.Args)
            {
                var name=@"(?<!\.)\b"+Regex.Escape(arg)+@"\b";
                // Only explicit contract guards mark an argument guarded.
                // assert raises AssertionError; unsafe indexing, None checks, or-clauses,
                // decimal thresholds and compound arithmetic expressions are not guards.
                var isGuarded=Kind=="empty"
                    ? Regex.IsMatch(line,
                        $@"^[ \t]*(?:if|elif)\b[^:\n]*(?:\bnot +{name}(?!\s*[\[\(.])|len\(\s*{name}\s*\)\s*(?:==\s*0(?![.\d])\b|<=\s*0(?![.\d])\b|<\s*1(?![.\d])\b|!=\s*0(?![.\d])\b|>\s*0(?![.\d])\b)|{name}\s*(?:==|!=)\s*(?:\[\]|\(\)|""""))|^[ \t]*(?:if|elif) +{name}\s*(?:and\b|:)")
                    : Regex.IsMatch(line,
                        $@"^[ \t]*(?:if|elif)\b[^:\n]*(?:(?:(?<=^[ \t]*(?:if|elif)\s+)|(?<=\b(?:and|or|not)\s+)|(?<=\(\s*)){name}\s*(?:<|<=|>|>=)\s*0(?![.\d])\b|(?:(?<=^[ \t]*(?:if|elif)\s+)|(?<=\b(?:and|or|not)\s+)|(?<=\(\s*))0(?![.\d])\s*(?:>|>=|<|<=)\s*{name}(?!\s*[+\-*/%&|^]))");
                if(isGuarded)scope.Guarded.Add(arg);
                if(scope.Guarded.Contains(arg))continue;

                if(Kind=="empty")
                {
                    var directRisk=
                        name+@"\s*\[[^:\]\n]+\]"
                        +@"|\b(?:min|max|next)\s*\(\s*(?:iter\s*\(\s*"+name+@"\s*\)|"+name+@")\s*\)"
                        +@"|"+name+@"\s*\.\s*pop\s*\(\s*[^,)\n]*\)";
                    if(Regex.IsMatch(line,directRisk))return Advice();
                    var iterRisk=
                        @"\bfor\b[^:\n]+\bin\s+(?:(?:enumerate|reversed|iter)\s*\(\s*)?"+name+@"\b"
                        +@"|\benumerate\s*\(\s*"+name+@"\b";
                    if(Regex.IsMatch(line,iterRisk))scope.Iterated.Add(arg);
                }
                else
                {
                    var risk=@"(?:\b(?:range|bytes|bytearray)\(\s*(?:-?\d+\s*,\s*)?"+name
                        +@"|"+name+@"\s*(?:[+*/%&|^]|<<|>>)|[\w\]\)]\s*\*{1,2}\s*"+name
                        +@"|\brange\(\s*\w+\s*,\s*"+name+@"\s*[,\)])";
                    if(Regex.IsMatch(line,risk))return Advice();
                    if(checkingAssert && Effect.StartsWith("raise ",StringComparison.Ordinal) &&
                       Regex.IsMatch(line,$@"(?:{name}\s*(?:>|>=)\s*0(?![.\d])\b|0(?![.\d])\s*(?:<|<=)\s*{name}|\bnot\s*\(?\s*{name}\s*<\s*0(?![.\d])\b)"))
                        return Advice();
                }
            }
        }
        while(scopes.Count>0)
        {
            if(scopes.Pop().Matched())return Advice();
        }
        return null;
    }
}
