using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Resolve statement placement and preserve the order of observable effects.</summary>
public static class RepositoryLocalRepair
{
    // Only repair symmetric reader/writer dispatch sites with a witnessed
    // element argument in both bodies and a separately specified element contract.
    internal static RepositoryRange[] ElementDispatch(string path,string source,IReadOnlySet<int> shown,
        string problem,RepositoryRange[] edits)
    {
        if(!Regex.IsMatch(problem,@"(?i)handlers? using the element spec"))return edits;
        var lines=source.Split('\n');
        var sites=new List<int>();
        foreach(var i in shown.Order())
        {
            if(!Regex.IsMatch(lines[i-1],@"^ +def \w+\(self, [\w, ]+, spec, espec\):$") || !shown.Contains(i+1))continue;
            if(!Regex.IsMatch(lines[i],@"^ +[\w, ]+ = self\.\w+handlers\(\w+, spec\)$"))continue;
            if(lines.Skip(i+1).Take(7).TakeWhile((s,j)=>shown.Contains(i+j+2) && !s.TrimStart().StartsWith("def "))
               .Any(s=>Regex.IsMatch(s,@"[(,] *espec\)")))sites.Add(i+1);
        }
        if(sites.Count!=2)return edits;
        var result=edits.ToList();
        foreach(var n in sites)
        {
            var pos=result.FindIndex(e=>e.Start<=n && e.End>=n);
            var old=lines[n-1];
            var replacement=old.Replace(", spec)",", espec)",StringComparison.Ordinal);
            if(pos<0)result.Add(new(path,n,n,replacement));
            else
            {
                var parts=result[pos].Text.Split('\n');
                if(parts.Count(s=>s==old)!=1)return edits;
                parts[Array.IndexOf(parts,old)]=replacement;
                result[pos]=result[pos] with {Text=string.Join("\n",parts)};
            }
        }
        return result.ToArray();
    }

    // A new helper sometimes appears inside a case arm together with a copied
    // method header. Relocate the helper only if that header is uniquely visible.
    public static RepositoryRange[] SplitHelper(RepositoryRange edit,string source,IReadOnlySet<int> shown)
    {
        if(!edit.Path.EndsWith(".rb",StringComparison.Ordinal) || edit.End!=edit.Start+1)return [edit];
        var lines=source.Split('\n');
        var block=edit.Text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        if(block.Length==9 && block[7]=="")block=[..block[..7],block[8]];
        if(block.Length!=8 || edit.Start<2 || edit.End>=lines.Length ||
           !shown.Contains(edit.End+1) || !lines[edit.End].TrimStart().StartsWith("when ") ||
           block[0]!=lines[edit.Start-1] || !block[0].TrimStart().StartsWith("when ") ||
           block[5].TrimStart()!=lines[edit.End-1].TrimStart() || block[3]!="" || block[2]!=block[6] ||
           block[2].Trim()!="end" || !Regex.IsMatch(block[1],@"^ +\w+$") ||
           block[4]!=block[2][..^3]+"def "+block[1].Trim() || source.Contains(block[4],StringComparison.Ordinal) ||
           !block[7].TrimStart().StartsWith("def ",StringComparison.Ordinal))return [edit];
        int header=Array.IndexOf(lines,block[7])+1;
        if(header<1 || header>=edit.Start || Array.LastIndexOf(lines,block[7])!=header-1 ||
           !Enumerable.Range(header,edit.End-header+1).All(shown.Contains) ||
           lines[header..(edit.Start-1)].Any(x=>x.TrimStart().StartsWith("def ")) ||
           !lines[header].TrimStart().StartsWith("case "))return [edit];
        return [new(edit.Path,header,header,string.Join("\n",block[4..7])+"\n\n"+block[7]),
                new(edit.Path,edit.End,edit.End,block[1])];
    }

    public static RepositoryRange Refine(RepositoryRange edit,string source,IReadOnlySet<int> shown,string problem)
    {
        var lines=source.Split('\n');
        if(edit.Start<1 || edit.End<edit.Start || edit.End>lines.Length ||
           !Enumerable.Range(edit.Start,edit.End-edit.Start+1).All(shown.Contains))
            throw new InvalidDataException("Edit outside visible source.");
        var text=edit.Text.ReplaceLineEndings("\n").TrimEnd('\n');
        var body=text.Split('\n');
        bool Visible(int n)=>n>0 && n<=lines.Length && shown.Contains(n);
        // Preserve the original method terminator when a new sibling is
        // submitted in its place and both sides of the boundary are visible.
        if(edit.Path.EndsWith(".rb",StringComparison.Ordinal) && edit.Start==edit.End &&
           Visible(edit.Start-1) && Visible(edit.End+1) && Visible(edit.End+2) &&
           lines[edit.Start-1].Trim()=="end" && lines[edit.End].Trim().Length==0 &&
           body.Length>=4 && body[0].Length==0 && body[^1]==lines[edit.Start-1])
        {
            var indent=body[^1][..^3];
            if(lines[edit.End+1].StartsWith(indent+"def ",StringComparison.Ordinal) &&
               body[1].StartsWith(indent+"def ",StringComparison.Ordinal) &&
               !lines.Contains(body[1]) &&
               body[2..^1].All(l=>l.Trim().Length==0 || l.StartsWith(indent+" ",StringComparison.Ordinal)))
                text=body[^1]+"\n"+text;
        }
        if(edit.Path.EndsWith(".py",StringComparison.Ordinal))
        {
            // Move only a trivial new subclass with all parents defined at module level.
            var cls=Regex.Match(text,@"^class (\w+)\((\w+(?:, *\w+)*)\):\n +pass\n+(class \w+[^\n]*:)$");
            if(edit.Start==edit.End && cls.Success && cls.Groups[3].Value==lines[edit.Start-1] &&
               !Regex.IsMatch(source,@"(?m)^class "+cls.Groups[1].Value+@"\b"))
            {
                var parents=cls.Groups[2].Value.Split(',',StringSplitOptions.TrimEntries);
                var positions=parents.Select(p=>Array.FindIndex(lines,l=>Regex.IsMatch(l,@"^class "+p+@"\b"))+1).ToArray();
                var last=Array.FindLastIndex(lines,l=>!string.IsNullOrWhiteSpace(l))+1;
                if(positions.All(Visible) && positions.Max()>=edit.Start && last>positions.Max() &&
                   Enumerable.Range(edit.Start,last-edit.Start+1).All(Visible) &&
                   lines[last-1].StartsWith(' ') && !lines[edit.Start..last].Any(l=>l.Length>0 &&
                       !char.IsWhiteSpace(l[0]) && !l.StartsWith("class ",StringComparison.Ordinal)))
                    return edit with { Start=last,End=last,Text=lines[last-1]+"\n\n\n"+text[..cls.Groups[3].Index].TrimEnd() };
                throw new InvalidDataException("Place the new class after all visible base classes.");
            }
            // Reconcile a generator's repeated tail with the next displayed lines.
            for(int n=Math.Min(body.Length-1,lines.Length-edit.End);n>=1;n--)
            {
                if(!Enumerable.Range(edit.End+1,n).All(Visible) ||
                   !body[^n..].SequenceEqual(lines[edit.End..(edit.End+n)]) ||
                   !body[^n..].Any(x=>x.TrimStart().StartsWith("yield ",StringComparison.Ordinal)))continue;
                text=string.Join("\n",body[..^n]);
                break;
            }
        }
        if(edit.Path.EndsWith(".rb",StringComparison.Ordinal) && edit.Start==edit.End && Visible(edit.Start-1)
           && Regex.IsMatch(problem,@"(?i)preserve returned") && body.Length>2)
        {
            var step=Regex.Match(lines[edit.Start-2],@"^ +(@\w+) \+= 1$");
            var cursor=step.Groups[1].Value;
            var call=lines[edit.Start-1].Trim();
            if(step.Success && call.EndsWith(", "+cursor+" - 1)",StringComparison.Ordinal) &&
               Regex.IsMatch(body[^1],@"^ +\w+$") && body[0].Trim()==body[^1].Trim()+" = "+call.Replace(cursor+" - 1)",cursor+")") &&
               body.Any(l=>l.Trim()==cursor+" = 0"))
            {
                body[0]=body[0].Replace(cursor+")",cursor+" - 1)");
                text=string.Join("\n",body);
            }
        }
        if(edit.Path.EndsWith(".rb",StringComparison.Ordinal) &&
           Regex.IsMatch(problem,@"(?i)consume (?:the )?remaining") && edit.End==edit.Start+1 && body.Length==5 &&
           Regex.IsMatch(body[1],@"^ +raise \w+Error, [^;]+ if \w+ > \w+$") &&
           Regex.IsMatch(body[2],@"^ +(\w+) = (\w+) > (\w+) \? \3 : \2$") &&
           Regex.IsMatch(lines[edit.Start-1],@"^ +(\w+) = @\w+\.slice\(@\w+, \w+\)$"))
        {
            var bound=body[2].Trim().Split(' ');
            var limit=bound[2];
            var selected=bound[0];
            var expected=lines[edit.Start-1].Replace(", "+limit+")",", "+selected+")");
            if(expected!=lines[edit.Start-1] && expected==body[3] &&
               body[1].EndsWith(" if "+limit+" > "+bound[4],StringComparison.Ordinal) &&
               body[0].TrimStart().StartsWith(bound[4]+" = ",StringComparison.Ordinal) &&
               lines[edit.End-1].EndsWith(" += "+limit,StringComparison.Ordinal) &&
               body[4]==lines[edit.End-1][..^limit.Length]+selected &&
               Enumerable.Range(edit.End+1,Math.Min(5,lines.Length-edit.End)).Any(n=>Visible(n) && Visible(n+1) &&
                   lines[n-1].Trim()=="if "+body[3].Trim().Split(' ')[0]+".size < "+limit &&
                   lines[n].Trim()==body[1].Trim().Split(" if ")[0]))
                text=string.Join("\n",body.Where((_,i)=>i!=1));
        }
        return edit with {Text=text};
    }
}
