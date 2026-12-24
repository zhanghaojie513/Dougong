using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Conservative edits based on visible source and witnessed Ruby return transformations.</summary>
public static class RepositoryPreflight
{
    public static RepositoryRange[] Prepare(IReadOnlyDictionary<string,string> files,
        Dictionary<string,HashSet<int>> shown, RepositoryRange[] edits, RepositoryLesson[] history)
    {
        var result = new List<RepositoryRange>();
        foreach (var group in edits.GroupBy(e => e.Path))
        {
            var lines = files[group.Key].Split('\n');
            var visible = shown[group.Key];
            var normalized = new List<RepositoryRange>();
            foreach (var edit in group)
            {
                var replacement = edit.Text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
                if (edit.Start!=edit.End && replacement.Length==edit.End-edit.Start+1 && group.Key.EndsWith(".rb",StringComparison.Ordinal))
                {
                    for (int i=0;i<replacement.Length;i++)
                    {
                        int line=edit.Start+i;
                        if (lines[line-1]!=replacement[i]) normalized.Add(new(group.Key,line,line,replacement[i]));
                    }
                }
                else normalized.Add(edit);
            }
            if (normalized.Any(e=>e.Text.Length==0) || normalized.Count==0 || normalized.Count>32)
                normalized=group.ToList();
            var occupied = normalized.SelectMany(e => Enumerable.Range(e.Start,e.End-e.Start+1)).ToHashSet();
            var wrappers = new List<(int Line,string Prefix)>();
            foreach (var e in normalized)
            {
                var text = e.Text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
                // A copied trailing block must have a substantive anchor, not just closing braces.
                for (int n=Math.Min(text.Length-1,lines.Length-e.End); n>=2; n--)
                {
                    if (!Enumerable.Range(e.End+1,n).All(i=>visible.Contains(i)&&!occupied.Contains(i)) ||
                        !text[^n..].Any(l=>l.Trim().Length>=12) ||
                        !text[^n..].SequenceEqual(lines[e.End..(e.End+n)])) continue;
                    text=text[..^n];
                    break;
                }
                result.Add(e with {Text=string.Join("\n",text)});
                if (!group.Key.EndsWith(".rb",StringComparison.Ordinal) || e.Start!=e.End || text.Length!=1) continue;
                var old = lines[e.Start-1].Trim();
                var wrap = Regex.Match(text[0].Trim(),@"^return (\w+\.\w+\.\w+\()(.+)\)$");
                if (wrap.Success && old=="return "+wrap.Groups[2].Value)
                    wrappers.Add((e.Start,wrap.Groups[1].Value));
            }
            if (wrappers.Count<2 || wrappers.Select(w=>w.Prefix).Distinct().Count()!=1) continue;
            var prefix=wrappers[0].Prefix;
            var suffix=prefix[prefix.IndexOf('.')..];
            if (!history.Any(h=>h.Change.Split('\n').Any(l=>l.StartsWith('+') && l.Contains(suffix,StringComparison.Ordinal)))) continue;
            var receiver=prefix[..prefix.IndexOf('.')];
            var start=wrappers.Min(w=>w.Line)-1;
            while (start>=0 && visible.Contains(start+1) && !lines[start].TrimStart().StartsWith("def ")) start--;
            if (start<0 || !visible.Contains(start+1) || !lines[start].Contains("("+receiver+",")) continue;
            var header=lines[start].Trim();
            var scopeIndent=lines[start].Length-lines[start].TrimStart().Length;
            var end=start+1;
            while (end<lines.Length && visible.Contains(end+1) && lines[end]!=new string(' ',scopeIndent)+"end") end++;
            if (end<wrappers.Max(w=>w.Line) || end>=lines.Length || !visible.Contains(end+1) ||
                !lines[start..end].Any(l=>l.Trim().StartsWith("case "+receiver+"."))) continue;
            var argument=Regex.Match(header,@",\s*(\w+)\)$").Groups[1].Value;
            if (argument.Length==0) continue;
            for (int i=start+1;i<end;i++)
            {
                if (occupied.Contains(i+1) || !lines[i-1].Trim().StartsWith("when ")) continue;
                var m=Regex.Match(lines[i],@"^(\s+return )("+Regex.Escape(argument)+@"|[A-Z]\w*\("+Regex.Escape(argument)+@"\))$");
                if (m.Success) result.Add(new(group.Key,i+1,i+1,m.Groups[1].Value+prefix+m.Groups[2].Value+")"));
            }
        }
        return result.Count>32 ? edits : result.ToArray();
    }
}
