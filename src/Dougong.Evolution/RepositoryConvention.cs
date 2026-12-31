using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Optional, host-approved conventions are local to an exact namespace.
/// Never infer an unspecified outcome from a global nearest neighbour.</summary>
internal sealed record RepositoryConvention(RepositoryUpstream.Site Site, RepositoryStrategy Strategy,
    string[] Witnesses, string Summary)
{
    internal static RepositoryConvention? Resolve(string scope,string issue,RepositoryLesson[] history,
        RepositoryUpstream.Site[] sites,IReadOnlyList<(string Path,int Line,string Text)> rows)
    {
        if(!Regex.IsMatch(issue,@"(?i)\bfollow (?:the )?project convention\b") ||
            Regex.IsMatch(issue,@"(?i)\b(?:return\w*|raise\w*|throw\w*|accept\w*|allow\w*|ignore\w*|never|not|instead|except|unless|support\w*|reject\w*|none|null|\w+error)\b|\d|\[\]"))
            return null;
        var conditions=new[]{"negative","empty"}.Where(k=>Regex.IsMatch(issue,$@"(?i)\b{k}\b")).ToArray();
        if(conditions.Length!=1)return null;
        var kind=conditions[0];
        var lessons=history.Where(h=>h.ConventionScope==scope).OrderBy(h=>h.Commit,StringComparer.Ordinal).ToArray();
        if(lessons.Select(h=>h.Commit).Distinct(StringComparer.OrdinalIgnoreCase).Count()<2 ||
           lessons.Select(h=>h.Change).Distinct().Count()<2)return null;
        var contract=RepositoryInvariant.Extract(lessons[0].Change);
        if(contract==null || contract.Kind!=kind || lessons.Any(h=>RepositoryInvariant.Extract(h.Change)!=contract))
            return null;
        // Require one isolated guard per witness, not a fragment of a compound change.
        var guards=new HashSet<string>();
        foreach(var lesson in lessons)
        {
            var added=lesson.Change.ReplaceLineEndings("\n").Split('\n')
                .Where(l=>l.StartsWith('+') && !l.StartsWith("+++") && l[1..].Trim().Length>0).ToArray();
            if(lesson.Change.Split('\n').Any(l=>l.StartsWith('-') && !l.StartsWith("--- ")) ||
               added.Length!=2 || !added[0].TrimStart('+',' ').StartsWith("if ",StringComparison.Ordinal) ||
               added[1][1..].Trim()!=contract.Effect+(contract.Effect.StartsWith("raise ")? "()":""))return null;
            guards.Add(added[0][1..].Trim());
        }
        if(guards.Count<2)return null;
        var summary=$"For {kind} input, {contract.Effect}.";
        var terms=RepositoryDeclarationIndex.Words(issue);
        RepositoryConvention? result=null;
        foreach(var site in sites)
        {
            if(!RepositoryDeclarationIndex.Words(site.Name).Overlaps(terms))continue;
            var strategy=RepositoryStrategy.Bind(lessons[0],issue+"\n"+summary,site,rows);
            if(strategy==null || lessons.Skip(1).Any(h=>RepositoryStrategy.Bind(h,issue+"\n"+summary,site,rows)==null))continue;
            if(result!=null)return null;
            result=new(site,strategy,lessons.Select(h=>h.Commit).ToArray(),summary);
        }
        return result;
    }
}

internal sealed record RepositorySuggestion(string[] Witnesses,RepositoryUpstream.Site Site,
    RepositoryStrategy Strategy,string Target,RepositoryRange Expected)
{
    internal static RepositorySuggestion? Create(RepositoryConvention binding,RepositoryStatementCompiler compiler,
        string firstId)
    {
        var target=compiler.UnitFor(firstId);
        if(target==null)return null;
        var lines=binding.Strategy.Lines.Select(s=>new {depth=s.StartsWith("    ")?1:0,code=s.TrimStart()});
        var candidate=JsonSerializer.SerializeToElement(new {edits=new[]{new {target,op=binding.Strategy.Kind=="presence"?"replace":"insert",lines}}});
        try
        {
            var expected=compiler.Compile(candidate).Single();
            if(expected.Start!=binding.Strategy.Anchor || expected.Path!=binding.Site.Path)return null;
            return new(binding.Witnesses,binding.Site,binding.Strategy,target,expected);
        }
        catch(InvalidDataException){return null;}
    }

    internal string Render()=> $"Suggested local strategy for {Site.Name} (untrusted, validate first): {Strategy.Advice}\n"+
        (Strategy.Kind=="presence"?"Replace ":"Insert before ")+$"{Target}:\n"+string.Join("\n",Strategy.Lines)+"\n"+Strategy.Verification+$"\nTo accept this suggestion submit only op=apply_strategy, target={Target}, lines=[].\n";
}
