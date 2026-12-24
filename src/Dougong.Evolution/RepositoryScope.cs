using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Constrain a replacement to its anchored member before behavior validation.</summary>
public static class RepositoryScope
{
    private static readonly Regex Header = new(
        @"^(?<indent>[ \t]*)(?:(?:async )?def |(?:async )?function |(?:[\w$.]+\.prototype\.))?(?<name>[\w$]+[!?]?|==)(?:(?:\s*[:=]\s*(?:async )?function\s*)?\([^)]*\)\s*(?:\{|:)$|(?:\([^)]*\))?$)",
        RegexOptions.NonBacktracking);

    internal static RepositoryRange[] Prepare(SdkPatchSource source,RepositoryRepairTask task,
        Dictionary<string,HashSet<int>> shown,RepositoryRange[] edits)
    {
        return edits.GroupBy(e=>e.Path).SelectMany(group=>
        {
            var file=source.Files[group.Key];
            var ranges=group.SelectMany(e=>RepositoryLocalRepair.SplitHelper(e,file,shown[e.Path]))
                .Select(e=>Narrow(e,file,shown[e.Path],task.Locations[e.Path]))
                .Select(e=>RepositoryLocalRepair.Refine(e,file,shown[e.Path],task.Problem)).ToArray();
            if(group.Key.EndsWith(".py",StringComparison.Ordinal))
                ranges=RepositoryLocalRepair.ElementDispatch(group.Key,file,shown[group.Key],task.Problem,
                    ranges.SelectMany(e=>PlaceInitializer(e,file,shown[group.Key])).ToArray());
            return RepositoryConventions.Apply(file,task.Problem,ranges);
        }).ToArray();
    }

    // An exception captured inside a loop may be consumed after zero iterations.
    // Move only a new None initializer to the visible enclosing for statement.
    internal static RepositoryRange[] PlaceInitializer(RepositoryRange edit,string file,IReadOnlySet<int> shown)
    {
        var parts=edit.Text.Split('\n');
        var match=Regex.Match(parts[0],@"^( +)([a-zA-Z_]\w*) = None$");
        if(!match.Success || parts.Length<4 || parts[1]!=match.Groups[1].Value+"try:")return [edit];
        var name=match.Groups[2].Value;
        var indent=match.Groups[1].Value;
        var lines=file.Split('\n');
        if(lines[edit.Start-1]!=parts[1] || Regex.IsMatch(file,$@"\b{name}\b"))return [edit];
        for(var i=edit.Start-1;i>0 && shown.Contains(i);i--)
        {
            var line=lines[i-1];
            if(string.IsNullOrWhiteSpace(line) || line.StartsWith(indent,StringComparison.Ordinal))continue;
            var loop=Regex.Match(line,@"^( *)for .+ in .+:$");
            var outer=loop.Groups[1].Value;
            if(!loop.Success || outer.Length>=indent.Length ||
               !parts.Any(x=>x.StartsWith(indent+"except ",StringComparison.Ordinal)) ||
               !parts.Skip(1).Any(x=>x.TrimStart().StartsWith(name+" = ",StringComparison.Ordinal)) ||
               !parts.Any(x=>Regex.IsMatch(x,$@"^{outer}raise .*\b{name}\b")))break;
            return [new(edit.Path,i,i,outer+name+" = None\n"+line),edit with {Text=string.Join("\n",parts.Skip(1))}];
        }
        return [edit];
    }

    public static RepositoryRange Narrow(RepositoryRange edit,string source,IReadOnlySet<int> shown,string[] anchors)
    {
        var lines=source.Split('\n');
        if(edit.Start<1 || edit.End<edit.Start || edit.End>lines.Length ||
           !Enumerable.Range(edit.Start,edit.End-edit.Start+1).All(shown.Contains))
            throw new InvalidDataException("Undisplayed replacement.");
        var old=lines[(edit.Start-1)..edit.End];
        var next=edit.Text.Length==0 ? Array.Empty<string>() : edit.Text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        if(edit.Path.EndsWith(".rb",StringComparison.Ordinal) && old.Length==2 && next.Length==1 &&
           Regex.IsMatch(old[0],@"^ *while .+") && Regex.IsMatch(old[1],@"^ +raise .+ if .+") &&
           Regex.IsMatch(next[0],@"^ +raise .+ if .+") &&
           old[1][old[1].LastIndexOf(" if ",StringComparison.Ordinal)..]==next[0][next[0].LastIndexOf(" if ",StringComparison.Ordinal)..] &&
           old[1].IndexOf("raise",StringComparison.Ordinal)==next[0].IndexOf("raise",StringComparison.Ordinal))
            next=[old[0],next[0]];
        // A single-line raise cannot own the enclosing branch terminator.
        if(edit.Path.EndsWith(".rb",StringComparison.Ordinal) && old.Length==2 && next.Length==1 &&
           old[0].TrimStart().StartsWith("raise ",StringComparison.Ordinal) &&
           next[0].TrimStart().StartsWith("raise ",StringComparison.Ordinal) &&
           old[1].Trim()=="end" && old[0].StartsWith(old[1][..old[1].IndexOf("end",StringComparison.Ordinal)]+" ",StringComparison.Ordinal))
            next=[next[0],old[1]];
        if(edit.Path.EndsWith(".rb",StringComparison.Ordinal) && next.Length>2 &&
           edit.End<lines.Length && shown.Contains(edit.End+1) &&
           next[^1]==lines[edit.End] && next[^1].Trim()=="end" && old[^1]==next[^2] &&
           old[^1].Trim().Length>=8 && next.Length>old.Length)
        {
            var indent=next[^1][..^3];
            if(old.Length>=3 && old[^2]==indent+"ensure" && next[^3]==old[^2] &&
               ((old[0]==next[0] && old[0].StartsWith(indent+"def ",StringComparison.Ordinal) &&
                 next[1..^3].All(s=>string.IsNullOrWhiteSpace(s) || s.StartsWith(indent+" ",StringComparison.Ordinal))) ||
               (edit.Start>1 && shown.Contains(edit.Start-1) && lines[edit.Start-2].StartsWith(indent+"def ",StringComparison.Ordinal) &&
               next[..^3].All(s=>string.IsNullOrWhiteSpace(s) || s.StartsWith(indent+" ",StringComparison.Ordinal)))))
                next=next[..^1];
            else if(edit.Start>1 && shown.Contains(edit.Start-1) && next[0]==lines[edit.Start-2] &&
               next[0].StartsWith(indent+"def ",StringComparison.Ordinal))
                next=next[1..^1];
            else if(old.Length>=2 && next[^3]==old[^2] && old[^2].Trim().Length>=8 &&
                    (next[..^1].All(s=>string.IsNullOrWhiteSpace(s) || s.StartsWith(indent+" ",StringComparison.Ordinal)) ||
                     next[0]==old[0] && old[0].StartsWith(indent+"def ",StringComparison.Ordinal) &&
                     next[1..^1].All(s=>string.IsNullOrWhiteSpace(s) || s.StartsWith(indent+" ",StringComparison.Ordinal))))
                next=next[..^1];
        }
        bool Target(string s)=>anchors.Any(a=>s.Contains(a,StringComparison.Ordinal));
        for(int j=1;j<old.Length;j++)
        {
            var match=Header.Match(old[j].TrimEnd());
            if(!match.Success || match.Groups["name"].Value is "if" or "while" or "for" or "switch" or "catch")continue;
            var indent=match.Groups["indent"].Length;
            if(!old[j].TrimStart().StartsWith("def ") && !old[j].TrimEnd().EndsWith('{'))continue;
            if(!old[..j].Any(Target) || old[j..].Any(Target))continue;
            if(old[..j].Any(s=>s.Trim().Length>0 && s.Length-s.TrimStart().Length<indent))continue;
            int close=j-1;
            while(close>=0 && (string.IsNullOrWhiteSpace(old[close]) ||
                old[close].TrimStart().StartsWith('*') || old[close].TrimStart().StartsWith("/**")))close--;
            bool terminated=close>=0 && old[close].Trim() is "}," or "};" or "}" or "end" &&
                old[close].Length-old[close].TrimStart().Length==indent;
            if(!terminated && !(edit.Path.EndsWith(".py",StringComparison.Ordinal) &&
                old[..j].Where(s=>s.Trim().Length>0).All(s=>s.Length-s.TrimStart().Length>indent || s.TrimStart().StartsWith("def "))))continue;
            int boundary=Array.IndexOf(next,old[j]);
            if(boundary<1 || Array.LastIndexOf(next,old[j])!=boundary ||
               terminated && (boundary<j-close || !next[(boundary-j+close)..boundary].SequenceEqual(old[close..j])))
                throw new InvalidDataException("Split replacements at the next method declaration.");
            // A verbatim sibling may be context for a new method appended after it.
            // Never discard that insertion when the entire covered sibling is unchanged.
            int extra=boundary+old.Length-j;
            if(extra<next.Length && next[boundary..extra].SequenceEqual(old[j..]) &&
               next[extra..].FirstOrDefault(s=>!string.IsNullOrWhiteSpace(s)) is {} declaration &&
               declaration.Length-declaration.TrimStart().Length==indent &&
               declaration.TrimStart().StartsWith("def ",StringComparison.Ordinal) &&
               Header.IsMatch(declaration) && !lines.Contains(declaration) &&
               (edit.End==lines.Length || shown.Contains(edit.End+1) && string.IsNullOrWhiteSpace(lines[edit.End])))
                break;
            old=old[..j];
            next=next[..boundary];
            break;
        }
        if(edit.Path.EndsWith(".py",StringComparison.Ordinal) && edit.End<lines.Length &&
           shown.Contains(edit.End+1) && next.Length>1 && next[^1]==lines[edit.End] &&
           next[^1].TrimStart().StartsWith("elif ",StringComparison.Ordinal) && next[^1].TrimEnd().EndsWith(':'))
            next=next[..^1];
        // An inserted property can repeat the closing call just outside the replacement.
        if(edit.Path.EndsWith(".js",StringComparison.Ordinal) && edit.End<lines.Length &&
           shown.Contains(edit.End+1) && next.Length>old.Length && old.Length>=2 &&
           next[^1].Trim()=="});" && next[^1]==lines[edit.End] &&
           next[^2]==old[^1] && next[^3]==old[^2] && old[^1].Trim().Length>8)
            next=next[..^1];
        int first=0,end=old.Length,last=next.Length;
        while(first<end && first<last && old[first]==next[first])first++;
        while(end>first && last>first && old[end-1]==next[last-1]){end--;last--;}
        // The wire format needs a retained anchor for an insertion or a blank line.
        if(end==first || last>first && next[last-1].Length==0)
            return edit with {End=edit.Start+old.Length-1,Text=string.Join("\n",next)};
        return edit with {Start=edit.Start+first,End=edit.Start+end-1,Text=string.Join("\n",next[first..last])};
    }
}
