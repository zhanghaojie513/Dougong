using System.Text.RegularExpressions;
using Site = Dougong.Evolution.RepositoryUpstream.Site;
using Decision = Dougong.Evolution.RepositoryTargetPolicy.TargetDecision;
using static Dougong.Evolution.RepositoryDeclarationIndex;

namespace Dougong.Evolution;

/// <summary>Source evidence for reminders only. Never grants edit permission or binds an edit.</summary>
internal sealed record RepositoryReminder(Decision Decision,string? Advice=null,bool Retargeted=false)
{
    private static readonly RepositoryInvariant Negative=new("negative","raise ValueError");
    private static readonly Regex PreservationClause=new(
        @"(?i)\b(?:without\s+(?:touching|changing|editing|modifying)|do\s+not\s+(?:touch|change|edit|modify)|preserv(?:e|ing)|leave\s+unchanged|(?:keep(?:ing)?|leav(?:e|ing))(?=\s+[^.;!?,\n]+?\s+(?:untouched|unchanged|intact)\b))\b[^.;!?,\n]*",
        RegexOptions.CultureInvariant);
    private static readonly HashSet<string> ContractNoise=new(StringComparer.OrdinalIgnoreCase)
        {"negative","raise","value","error","valueerror","zero","input","inputs","must","should","when","reject","throw"};

    internal static RepositoryReminder Resolve(string issue,Site[] sites,
        IReadOnlyList<(string Path,int Line,string Text)> rows,IReadOnlySet<int> strings,Decision current)
    {
        if(current.Site is not {} selected || !selected.Path.EndsWith(".py",StringComparison.Ordinal))
            return new(current);
        var protectedTokens=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(Match m in PreservationClause.Matches(issue))
            foreach(Match token in Regex.Matches(m.Value,@"\b[A-Za-z_]\w*\b"))
                protectedTokens.Add(token.Value);
        var activeIssue=PreservationClause.Replace(issue," ");
        var clause=Negative.RequestedClauses(activeIssue);
        if(clause.Length!=1)return new(current);
        var terms=Words(clause[0]);
        var pinned=current.Ranked.Any(c=>c.ExactPath) ||
            RepositoryEditBoundary.FindExplicitTargets(activeIssue,sites).Length>0 ||
            sites.GroupBy(s=>s.Name,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1);

        string[] Body(Site site)
        {
            var start=Enumerable.Range(0,rows.Count).FirstOrDefault(i=>rows[i].Path==site.Path && rows[i].Line==site.Line,-1);
            if(start<0)return [];
            var baseIndent=RepositoryInvariant.LeadingIndent(rows[start].Text);

            return rows.Skip(start).TakeWhile((r,i)=>r.Path==site.Path && (i==0 || (
                    !Regex.IsMatch(r.Text,@"^(?:@|class |(?:async )?def |if __name__)") &&
                    (baseIndent==0 || r.Text.Trim().Length==0 || RepositoryInvariant.LeadingIndent(r.Text)>baseIndent || r.Text.TrimStart().StartsWith('#')))))
                .Select((r,i)=>strings.Contains(start+i+1)?"":RepositoryInvariant.StripCodeNoise(r.Text)).ToArray();
        }

        // A method and its named input can disambiguate same-name classes
        // across modules. This affects only the reminder, never edit permissions.
        if(current.Reason=="ranked-by-symptoms" && !current.Ranked.Any(c=>c.ExactPath) &&
           RepositoryEditBoundary.FindExplicitTargets(activeIssue,sites).Length==0)
        {
            var methods=new List<(Site Site,string Method,string Parameter)>();
            foreach(var site in sites.Where(s=>s.Path.EndsWith(".py",StringComparison.Ordinal) && !protectedTokens.Contains(s.Name)))
            {
                var lines=Body(site);
                if(lines.Length==0 || !lines[0].StartsWith("class ",StringComparison.Ordinal))continue;
                for(int i=1;i<lines.Length;i++)
                {
                    if(!RepositoryInvariant.TryExtractSignature(lines,i,out var last,out var method,out var indent,out var args) ||
                       indent!=4 || method.StartsWith('_') || protectedTokens.Contains(method) ||
                       !Regex.IsMatch(clause[0],$@"\b{Regex.Escape(method)}\b"))continue;
                    foreach(var part in RepositoryInvariant.SplitTopLevelParameters(args))
                    {
                        var arg=Regex.Match(part,@"^[A-Za-z_]\w*").Value;
                        if(arg.Length==0 || arg is "self" or "cls" ||
                           !Regex.IsMatch(clause[0],$@"\bnegative(?: or zero)? {Regex.Escape(arg)}\b"))continue;
                        if(lines.Skip(last+1).TakeWhile(l=>l.Length==0 || RepositoryInvariant.LeadingIndent(l)>indent)
                            .Any(l=>Regex.IsMatch(l,$@"\b{Regex.Escape(arg)}\b")))
                            methods.Add((site,method,arg));
                    }
                }
            }
            if(methods.Count>1)return new(current with {Site=null,Reason="no-unique-implementation"});
            if(methods.Count==1)
            {
                var (site,method,arg)=methods[0];
                return new(current with {Site=site,Reason="operation-parameter"},
                    $"Check {arg} in {method} against the requested negative-input contract. The witnessed outcome was raise ValueError. Preserve other modes.",true);
            }
        }

        var source=Body(selected);
        if(source.Length==0)return new(current);
        var advice=Inspect(source,terms);
        if(advice!=null || pinned)return new(current,advice);
        var empty=source[0].StartsWith("class ",StringComparison.Ordinal) &&
            source.Skip(1).All(l=>l.Trim() is "" or "pass" or "...");
        var noun=current.Reason=="exact-name" && Regex.IsMatch(selected.Name,@"^[a-z]+$") && (
            Regex.IsMatch(clause[0],$@"\bnegative\b[^.;!?\n]*\b{Regex.Escape(selected.Name)}\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant) ||
            Regex.IsMatch(clause[0],$@"\b{Regex.Escape(selected.Name)}\b[^.;!?\n]{{0,30}}\b(?:is|are|be|becomes?|goes?)\s+(?:a\s+)?negative\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant));
        if(!empty && !noun)return new(current);

        var operationTerms=new HashSet<string>(terms,StringComparer.OrdinalIgnoreCase);
        operationTerms.ExceptWith(Words(selected.Name));
        operationTerms.ExceptWith(ContractNoise);

        var candidates=new List<RepositoryReminder>();
        foreach(var site in sites.Where(s=>s!=selected && !s.Name.StartsWith('_') && s.Path.EndsWith(".py",StringComparison.Ordinal) && !protectedTokens.Contains(s.Name)))
        {
            var lines=Body(site);
            if(lines.Length==0)continue;
            if(empty && Inspect(lines,terms) is {} hint)
                candidates.Add(new(current with {Site=site,Reason="input-evidence"},hint,true));
            if(noun && Words(site.Name).Overlaps(operationTerms) &&
               RepositoryInvariant.TryExtractSignature(lines,0,out var end,out _,out _,out var parameters) &&
               RepositoryInvariant.SplitTopLevelParameters(parameters).Any(p=>Regex.Match(p,@"^\w+").Value==selected.Name) &&
               lines.Skip(end+1).Any(l=>Regex.IsMatch(l,@"\b"+selected.Name+@"\b")))
                candidates.Add(new(current with {Site=site,Reason="operation-parameter"},null,true));
        }
        if(candidates.Count==1)return candidates[0];
        return empty || candidates.Count>1 ? new(current with {Site=null,Reason="no-unique-implementation"}) : new(current);
    }

    private static bool AlreadyGuarded(string[] body,int beforeIndex,string arg)
    {
        for(int k=0;k<beforeIndex;k++)
            if(RepositoryInvariant.IsNumericGuarded(body[k],arg))return true;
        return false;
    }

    private static bool ReturnsPropertySetter(string[] block,string setterName,string fieldParam)
    {
        var setterPattern=$@"\blambda\s+self\s*,\s*(\w+)\s*:\s*self\.{Regex.Escape(setterName)}\({Regex.Escape(fieldParam)}\s*,\s*\1\)\s*(?:,|\)|$)";
        int? skippedIndent=null;
        for(int i=0;i<block.Length;i++)
        {
            var trimmed=block[i].Trim();
            if(trimmed.Length==0)continue;
            var indent=RepositoryInvariant.LeadingIndent(block[i]);
            if(skippedIndent is int nested)
            {
                if(indent>nested)continue;
                skippedIndent=null;
            }
            if(Regex.IsMatch(block[i],@"^\s*(?:(?:async\s+)?def|class)\b"))
            {
                skippedIndent=indent;
                continue;
            }
            if(!Regex.IsMatch(block[i],@"^\s*return\s+property\("))continue;
            var depth=0;
            for(int k=i;k<block.Length;k++)
            {
                var line=block[k];
                if(Regex.IsMatch(line,setterPattern))return true;
                foreach(var ch in line)
                {
                    if(ch=='(')depth++;
                    else if(ch==')' && depth>0)depth--;
                }
                if(depth==0)break;
            }
        }
        return false;
    }

    private static string? Inspect(string[] lines,HashSet<string> terms)
    {
        var isClass=lines[0].StartsWith("class ",StringComparison.Ordinal);
        var classBodyIndent=isClass
            ? lines.Skip(1).Where(l=>l.Trim().Length>0 && !l.TrimStart().StartsWith('#'))
                .Select(RepositoryInvariant.LeadingIndent).FirstOrDefault()
            : 0;
        var hints=new List<string>();
        for(int i=0;i<lines.Length;i++)
        {
            if(!RepositoryInvariant.TryExtractSignature(lines,i,out var end,out var name,out var indent,out var parameters))continue;
            if(isClass ? (classBodyIndent==0 || indent!=classBodyIndent) : i!=0)continue;
            var args=RepositoryInvariant.SplitTopLevelParameters(parameters);
            var body=lines.Skip(end+1).TakeWhile(l=>l.Length==0 || RepositoryInvariant.LeadingIndent(l)>indent)
                .TakeWhile(l=>!Regex.IsMatch(l,@"^\s*(?:async +)?(?:def|class)\b")).ToArray();
            if(!isClass || name=="__init__")
            {
                for(int k=0;k<body.Length;k++)
                {
                    var line=body[k];
                    var m=Regex.Match(line,@"^\s*(?:self\.\w+\s*=|return)\s*max\(\s*int\((\w+)\),\s*[01]\s*\)\s*$");
                    var arg=m.Groups[1].Value;
                    if(!m.Success || !args.Any(p=>Regex.Match(p,@"^\w+").Value==arg) ||
                       Words(arg).Intersect(terms).Count()<2 || AlreadyGuarded(body,k,arg))continue;
                    hints.Add("Check the lower bound before conversion and clamping. Use the requested boundary, including the specified treatment of zero.");
                }
            }
            if(!isClass || args.Length!=3 || args[0]!="self" || !Regex.IsMatch(args[2],@"^\w+\s*:\s*int$"))continue;
            var key=Regex.Match(args[1],@"^\w+").Value;
            var value=Regex.Match(args[2],@"^\w+").Value;
            var writeIdx=Array.FindIndex(body,l=>Regex.IsMatch(l,$@"^\s*self\[(?:\w+\({key}\)|{key})\]\s*=\s*\w+\({value}\)\s*$"));
            if(key=="" || writeIdx<0 || AlreadyGuarded(body,writeIdx,value))continue;
            // Require a property factory linking this setter to the reported field in the same scope.
            for(int j=0;j<lines.Length;j++)
            {
                if(!RepositoryInvariant.TryExtractSignature(lines,j,out var last,out var factory,out var margin,out var inputs))continue;
                var field=Regex.Match(inputs,@"^\w+").Value;
                if(field=="")continue;
                var blockEnd=last+1;
                while(blockEnd<lines.Length && (lines[blockEnd].Trim().Length==0 || RepositoryInvariant.LeadingIndent(lines[blockEnd])>margin))
                    blockEnd++;
                var block=lines[(last+1)..blockEnd];
                if(!ReturnsPropertySetter(block,name,field))continue;
                var escapedFactory=Regex.Escape(factory);
                var shadowPattern=$@"^\s*(?:(?:(?:async\s+)?def|class)\s+{escapedFactory}\b|del\s+.*\b{escapedFactory}\b|(?:[\w.]+\s*,\s*)*{escapedFactory}(?:\s*:\s*[^=\n]+)?(?:\s*,\s*[\w.]+)*\s*=(?!=))";
                int? nestedDefIndent=null;
                for(int k=blockEnd;k<lines.Length;k++)
                {
                    var l=lines[k];
                    if(l.Trim().Length==0)continue;
                    var ind=RepositoryInvariant.LeadingIndent(l);
                    if(ind<margin)break;
                    if(nestedDefIndent is int nested)
                    {
                        if(ind>nested)continue;
                        nestedDefIndent=null;
                    }
                    if(Regex.IsMatch(l,shadowPattern))break;
                    if(Regex.IsMatch(l,@"^\s*(?:(?:async\s+)?def|class)\b"))
                    {
                        nestedDefIndent=ind;
                        continue;
                    }
                    if(ind!=margin)continue;
                    var m=Regex.Match(l,$@"^\s*cls\.(\w+)\s*=\s*{escapedFactory}\(");
                    if(m.Success && Words(m.Groups[1].Value).Any(w=>w.Length>=4 && terms.Contains(w)))
                        hints.Add("Check the requested numeric property before its keyed write. Preserve other keys and the specified zero behavior.");
                }
            }
        }
        return hints.Count==1?hints[0]:null;
    }
}
