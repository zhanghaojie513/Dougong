using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>
/// A suggestion, never an edit. Rebuild a small, closed guard vocabulary from a
/// witnessed change and one visible function. Do not copy historical identifiers,
/// messages, expressions or arbitrary source into a target.
/// </summary>
internal sealed record RepositoryStrategy(string Advice,string Kind,int Anchor,string[] Lines,string Verification)
{
    private static readonly Regex Boundary=new(@"^[ \t]*(?:(?:async[ \t]+)?def\b|class\b|@)");
    private static readonly Regex Text=new("""'(?:\\.|[^'\\])*'|"(?:\\.|[^"\\])*"|#.*""");
    private static readonly Regex Effect=new(@"^(?:raise (?:ValueError|TypeError)|return (?:None|\[\]|-?(?:0|[1-9][0-9]{0,17})))$");
    private static readonly HashSet<string> GenericNegativeNouns=new(
        "input inputs value values number numbers integer integers int ints float floats argument arguments arg args param params parameter parameters operand operands element elements item items".Split(),
        StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> GenericEmptyNouns=new(
        "input inputs value values sequence sequences list lists array arrays iterable iterables collection collections string strings str text container containers argument arguments arg args param params parameter parameters interval intervals range ranges slice slices".Split(),
        StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> RoleHeadStopwords=new(
        "a an the by at in on for to of with from or and is are be was were if when while that than then as not no into over under must should will may can instead before after during without within only also just still already always never raise raises return returns throw throws default runtime error exception".Split(),
        StringComparer.OrdinalIgnoreCase);

    private static bool MatchesRole(string parameter,string role)
    {
        static string Stem(string s)=>s.Length>3 && s.EndsWith('s') && !s.EndsWith("ss",StringComparison.Ordinal)?s[..^1]:s;
        var target=Stem(role.ToLowerInvariant());
        var normalized=Stem(parameter.ToLowerInvariant());
        if(normalized==target)return true;
        return parameter.Split('_',StringSplitOptions.RemoveEmptyEntries)
            .Any(part=>Stem(part.ToLowerInvariant())==target);
    }

    private static bool? ClassifyScalarNumericAnnotation(string? annotation)
    {
        if(string.IsNullOrWhiteSpace(annotation))return null;
        var normalized=annotation.Trim().Trim('"','\'');
        var opt=Regex.Match(normalized,@"^(?:(?:t|typing)\.)?Optional\s*\[(.+)\]$");
        if(opt.Success)normalized=opt.Groups[1].Value.Trim().Trim('"','\'');
        var unionParts=normalized.Split('|',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
            .Select(p=>p.Trim('"','\'')).Where(p=>p!="None").ToArray();
        if(unionParts.Length==0)return null;
        const string scalarNumeric=@"^(?:(?:numbers|decimal|typing|t)\.)?(?:int|float|Number|Real|Decimal|SupportsInt|SupportsFloat)$";
        return unionParts.All(p=>Regex.IsMatch(p,scalarNumeric));
    }

    private static bool LooksNumeric(string name,string? annotation,string[] executable)
    {
        if(ClassifyScalarNumericAnnotation(annotation) is {} classified)return classified;
        var id=@"(?<!\.)\b"+Regex.Escape(name)+@"\b";
        return executable.Any(line=>Regex.IsMatch(line,
            $@"(?:{id}\s*(?:[+\-*/%&|^]|<<|>>|<|<=|>|>=)|(?:[+\-*/%&|^]|<<|>>|<|<=|>|>=)\s*{id}|\b(?:range|bytes|bytearray)\s*\([^)]*{id}|^ *assert\b[^#\n]*(?:{id}\s*(?:<|<=|>|>=)|(?:<|<=|>|>=)\s*{id}))"));
    }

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

    // A class is the editable site. Bind only a direct constructor assignment,
    // comparing the stored integer so conversion is performed exactly once.
    internal static RepositoryStrategy? Constructor(string issue,
        RepositoryUpstream.Site site,string[] file,IReadOnlyList<(string Path,int Line,string Text)> rows)
    {
        if(!file[site.Line-1].StartsWith("class ",StringComparison.Ordinal) ||
           !site.Path.EndsWith(".py",StringComparison.Ordinal))return null;
        var request=Regex.Match(issue,
            @"^(?<subject>[a-z0-9_ ]+?) (?:initialization|construction|constructor) (?:must|should) raise ValueError for (?:a )?negative(?<zero> or zero)? (?<role>[a-z_]\w*(?: [a-z_]\w*)?)\.(?: Preserve (?<controls>[a-z_ ]+)\.)?$",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        static string Compact(string s)=>s.Replace(" ","").Replace("_","").ToLowerInvariant();
        if(!request.Success || Compact(request.Groups["subject"].Value)!=Compact(site.Name))return null;
        var zero=request.Groups["zero"].Success;
        var role=request.Groups["role"].Value.ToLowerInvariant();
        var controls=request.Groups["controls"].Value.ToLowerInvariant();
        if(controls.Length>0 && !Regex.IsMatch(controls,
            "^"+(zero?"":"(?:zero and )?")+"positive "+Regex.Escape(role)+"s?$"))return null;

        var start=site.Line-1;
        var end=start+1;
        while(end<file.Length && (string.IsNullOrWhiteSpace(file[end]) || file[end].StartsWith(' ') || file[end].StartsWith('#')))end++;
        var scope=file[(start+1)..end];
        var constructors=Enumerable.Range(0,scope.Length).Where(i=>Regex.IsMatch(scope[i],@"^    def __init__\(")).ToArray();
        if(constructors.Length!=1 || scope.Any(l=>Regex.IsMatch(l,@"^    def __(?:setattr|getattribute)__\(")))return null;
        var ctor=constructors[0];
        if(scope.Take(ctor).Any(l=>!string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith('#')) ||
           !RepositoryInvariant.TryExtractSignature(scope,ctor,out var last,out _,out _,out var raw))return null;
        var args=RepositoryInvariant.SplitTopLevelParameters(raw);
        if(args.FirstOrDefault()!="self" || args.Any(p=>Regex.IsMatch(p,@"^\**(?:int|ValueError)\b")))return null;
        // Count all role matches before checking defaults. An optional parameter
        // with a matching name is still a competing interpretation.
        var candidates=args.Skip(1).Select(p=>(Part:p,Name:Regex.Match(p,@"^[a-zA-Z_]\w*").Value))
            .Where(p=>p.Name.Length>0 && (Compact(p.Name)==Compact(role) || role==p.Name+" width")).ToArray();
        if(candidates.Length!=1)return null;
        var (part,name)=candidates[0];
        if(!Regex.IsMatch(part,@"^\w+(?:\s*:\s*int)?(?:\s*=\s*\d+)?$") ||
           zero && Regex.IsMatch(part,@"=\s*0+$"))return null;
        if(scope.Any(l=>Regex.IsMatch(l,$@"^    def {name}\(")))return null;
        var body=scope.Skip(last+1).TakeWhile(l=>string.IsNullOrWhiteSpace(l) || l.StartsWith("        ",StringComparison.Ordinal)).ToArray();
        if(body.Any(l=>l.Contains("\"\"\"") || l.Contains("'''") ||
            Regex.IsMatch(l,@"^\s*(?:int|ValueError|self)\s*[:=]")))return null;
        var assignment=Array.FindIndex(body,l=>Regex.IsMatch(l,$@"^        self\.{name} = int\({name}\)\s*$"));
        if(assignment<0)return null;
        var next=assignment+1;
        while(next<body.Length && (string.IsNullOrWhiteSpace(body[next]) || body[next].TrimStart().StartsWith('#')))next++;
        if(next>=body.Length || !Regex.IsMatch(body[next],@"^        [a-zA-Z_]") ||
           body.Take(assignment).Any(l=>Regex.IsMatch(RepositoryInvariant.StripCodeNoise(l),$@"\b(?:{name}|ValueError)\b")) ||
           body.Skip(assignment+1).Any(l=>Regex.IsMatch(RepositoryInvariant.StripCodeNoise(l),$@"\b{name}\b")))return null;
        var firstBodyLine=site.Line+last+2;
        var anchor=firstBodyLine+next;
        if(!rows.Any(r=>r.Path==site.Path && r.Line==anchor && r.Text==file[anchor-1].TrimEnd()) ||
           !rows.Any(r=>r.Path==site.Path && r.Line==firstBodyLine+assignment))return null;
        var comparison=zero?"<=":"<";
        return new($"Validate the converted {name} in __init__.","negative",anchor,
            [$"if self.{name} {comparison} 0:","    raise ValueError()"],
            $"Verify ValueError for negative {name}, {(zero?"rejection":"preservation")} of zero and unchanged positive inputs.");
    }

    internal static RepositoryStrategy? Bind(RepositoryLesson lesson,string issue,RepositoryUpstream.Site site,
        IReadOnlyList<(string Path,int Line,string Text)> rows,RepositoryStrategy? constructor=null)
    {
        if(!site.Path.EndsWith(".py",StringComparison.Ordinal) ||
           !lesson.Before.Any(x=>x) || !lesson.Before.Any(x=>!x) ||
           lesson.Before.Length!=lesson.After.Length || !lesson.After.All(x=>x))return null;
        var contract=RepositoryInvariant.Extract(lesson.Change);
        if(contract is not {Kind:"negative" or "empty"} || !Effect.IsMatch(contract.Effect) ||
           !Standalone(lesson.Change,contract))return null;

        var start=Enumerable.Range(0,rows.Count).FirstOrDefault(i=>rows[i].Path==site.Path && rows[i].Line==site.Line,-1);
        if(start<0)return null;
        if(rows[start].Text.StartsWith("class ",StringComparison.Ordinal))
            return contract is {Kind:"negative",Effect:"raise ValueError"} && contract.Requested(issue)?constructor:null;
        var fileRows=rows.Skip(start).TakeWhile(r=>r.Path==site.Path).Select(r=>r.Text).ToArray();
        if(!RepositoryInvariant.TryExtractSignature(fileRows,0,out var sigEnd,out var defName,out var indent,out var rawParams) ||
           defName!=site.Name)return null;
        var rawBodyList=new List<(string Path,int Line,string Text)>();
        string? rawTriple=null;
        for(int i=start+sigEnd+1;i<rows.Count;i++)
        {
            var r=rows[i];
            if(r.Path!=site.Path || r.Line<=rows[start+sigEnd].Line)break;
            var wasInTriple=rawTriple!=null;
            if(!wasInTriple && !string.IsNullOrWhiteSpace(r.Text) && RepositoryInvariant.LeadingIndent(r.Text)<=indent)
                break;
            RepositoryInvariant.AdvancePythonTripleQuote(r.Text,ref rawTriple);
            if(wasInTriple || (!string.IsNullOrWhiteSpace(r.Text) && !r.Text.TrimStart().StartsWith('#')))
                rawBodyList.Add(r);
        }
        string? docQuote=null;
        var body=rawBodyList.Where(r=>!RepositoryInvariant.ConsumeTripleQuoteDocstring(r.Text,ref docQuote)).ToArray();
        if(body.Length==0)return null;
        var executable=body.Select(r=>RepositoryInvariant.StripCodeNoise(r.Text)).ToArray();
        if(Boundary.IsMatch(executable[0]) ||
           Regex.IsMatch(executable[0],@"^[ \t]*(?:else|elif|except|finally|case)\b"))return null;
        var outerLines=new List<string>(executable.Length);
        int? nestedIndent=null;
        foreach(var l in executable)
        {
            var t=l.Trim();
            if(t.Length==0)continue;
            var lIndent=RepositoryInvariant.LeadingIndent(l);
            if(nestedIndent.HasValue)
            {
                if(lIndent>nestedIndent.Value)continue;
                nestedIndent=null;
            }
            if(Regex.IsMatch(l,@"^[ \t]*(?:async[ \t]+)?(?:def|class)\b"))
            {
                nestedIndent=lIndent;
                continue;
            }
            outerLines.Add(l);
        }
        var outerExecutable=outerLines.ToArray();
        if(outerExecutable.Length==0 || outerExecutable.Any(l=>Regex.IsMatch(l,@"\byield\b")))return null;

        // Reuse the retrieval layer's condition, outcome, argument and operation
        // tests. Mask opposite-domain phrases (non-negative / non-empty) so they
        // never bind the wrong parameter or shadow a later role mismatch.
        issue=RepositoryInvariant.NormalizeCondition(issue);
        var maskedIssue=Regex.Replace(issue,@"\b(?:not|never|non)[ -]+(?:negative|empty)\b",
            "opposite-domain",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        var args=new List<string>();
        var annotations=new Dictionary<string,string?>(StringComparer.Ordinal);
        foreach(var part in RepositoryInvariant.SplitTopLevelParameters(rawParams))
        {
            if(part is "" or "/" or "*")continue;
            // Variadic containers are never scalar guard operands. Keep parsing
            // the keyword-only parameters that follow a positional collector.
            var collector=Regex.Match(part,@"^\*{1,2}([A-Za-z_]\w*)$");
            if(collector.Success)
            {
                if(Regex.IsMatch(maskedIssue,$@"\b{contract.Kind} +{collector.Groups[1].Value}\b",RegexOptions.IgnoreCase))
                    return null;
                continue;
            }
            var param=Regex.Match(part,@"^(?<id>[A-Za-z_][A-Za-z_0-9]*)(?:\s*:\s*(?<type>[^=]*))?(?:\s*=.*)?$");
            if(!param.Success)return null;
            var name=param.Groups["id"].Value;
            if(name is "self" or "cls")continue;
            args.Add(name);
            var typeText=param.Groups["type"].Success?param.Groups["type"].Value.Trim():null;
            annotations[name]=string.IsNullOrWhiteSpace(typeText)?null:typeText;
        }
        var named=args.Where(a=>Regex.IsMatch(maskedIssue,$@"\b{contract.Kind} +{Regex.Escape(a)}\b",RegexOptions.IgnoreCase)).ToArray();
        if(named.Length>1)return null;
        if(args.Count>=2 && named.Length==0)
        {
            // When multiple parameters exist and none is explicitly named, abstain if
            // any clause specifies an unmatched semantic role (e.g. "negative divisor")
            // or if multiple parameters are plausibly numeric for a negative guard.
            var generic=contract.Kind=="negative"?GenericNegativeNouns:GenericEmptyNouns;
            foreach(Match roleMatch in Regex.Matches(maskedIssue,$@"\b{contract.Kind} +([A-Za-z_]\w*)(?: +([A-Za-z_]\w*))?\b",RegexOptions.IgnoreCase))
            {
                var role=roleMatch.Groups[1].Value;
                var head=roleMatch.Groups[2].Success && !RoleHeadStopwords.Contains(roleMatch.Groups[2].Value)
                    ? roleMatch.Groups[2].Value : null;
                if(args.Any(a=>MatchesRole(a,role) || (head!=null && MatchesRole(a,head))))
                    continue;
                if(!generic.Contains(role))
                    return null;
            }
            if(contract.Kind=="negative" && args.Count(a=>LooksNumeric(a,annotations[a],outerExecutable))>=2)
                return null;
        }
        string? selected=null;
        foreach(var arg in args)
        {
            if(named.Length==1 && named[0]!=arg)continue;
            if(contract.Kind=="negative" && ClassifyScalarNumericAnnotation(annotations[arg])==false)continue;
            var source=outerExecutable.Prepend($"def subject({arg}):").ToArray();
            if(contract.Bind(issue,source)==null)continue;
            if(selected!=null || outerExecutable.Any(line=>Regex.IsMatch(line,
                $@"^[ \t]*{arg} *(?::[^=]+)?=(?!=)|\.\s*{arg}\b|\b{arg} +(?:and|or)\b|\bif +{arg} +else\b")))
                return null;
            selected=arg;
        }
        if(selected==null)return null;
        // Do not insert a numeric ordering comparison ahead of a type check on the same parameter.
        if(contract.Kind=="negative" &&
           outerExecutable.Any(line=>Regex.IsMatch(line,$@"\b(?:isinstance|type)\s*\(\s*{Regex.Escape(selected)}\b")))
            return null;
        // A named parameter in the request must agree with the risky operand.
        if(args.Any(a=>a!=selected && Regex.IsMatch(maskedIssue,$@"\b{contract.Kind} +{Regex.Escape(a)}\b",RegexOptions.IgnoreCase)))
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
