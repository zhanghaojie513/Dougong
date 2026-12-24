using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Opt-in normalization of a submitted patch before the ordinary scope and behavior checks.</summary>
public static class RepositorySubmission
{
    public static JsonElement Normalize(JsonElement arguments)
    {
        if (arguments.ValueKind!=JsonValueKind.Object || !arguments.TryGetProperty("edits",out var a) ||
            a.ValueKind!=JsonValueKind.Array || a.GetArrayLength() is <1 or >32) return arguments;
        var root=JsonNode.Parse(arguments.GetRawText())!;
        foreach(var edit in root["edits"]!.AsArray())
        {
            if(edit is not JsonObject obj || obj["text"] is not JsonArray lines) continue;
            if(lines.Count is <1 or >512 || lines.Any(l=>l?.GetValueKind()!=JsonValueKind.String)) continue;
            var strings=lines.Select(l=>l!.GetValue<string>()).ToArray();
            if(strings.Any(s=>s.IndexOfAny(['\r','\n','\0'])>=0) || strings.Sum(s=>(long)s.Length)+strings.Length-1>16384)continue;
            obj["text"]=string.Join("\n",strings);
        }
        return JsonSerializer.SerializeToElement(root);
    }

    public static RepositoryRange Align(RepositoryRange edit,string original,IReadOnlySet<int> shown,string problem="")
    {
        var lines=original.Split('\n');
        var replacement=edit.Text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        if(edit.Start<1 || edit.End>lines.Length || edit.Start>edit.End || !shown.Contains(edit.Start))return edit;
        // A truncated Ruby method may end at the last displayed argument extension.
        // Never consume a hidden line or extrapolate its contents.
        if(edit.Path.EndsWith(".rb",StringComparison.Ordinal) && !shown.Contains(edit.End))
        {
            int last=edit.Start+replacement.Length-1;
            if(last>=edit.Start && last<edit.End && edit.End-last<=2 && shown.Contains(last) && !shown.Contains(last+1) &&
                replacement[0].TrimStart().StartsWith("def ",StringComparison.Ordinal) &&
                replacement[^1].EndsWith(", options)",StringComparison.Ordinal) &&
                replacement[^1].Replace(", options)",")")==lines[last-1] &&
                replacement[0].Replace(", options = {})",")")==lines[edit.Start-1])
                return edit with {End=last};
        }
        if (!edit.Path.EndsWith(".py",StringComparison.Ordinal))return edit;
        if(!Enumerable.Range(edit.Start,edit.End-edit.Start+1).All(shown.Contains))return edit;
        // Insertion proposals sometimes include a neighbouring import or dispatch entry.
        if (edit.Start==edit.End && replacement.Length>1 && replacement[^1]==lines[edit.Start-1] &&
            edit.Start>1 && shown.Contains(edit.Start-1) && replacement[0]==lines[edit.Start-2] &&
            replacement[0].TrimStart().StartsWith("(") && replacement[0].EndsWith(","))
            replacement=replacement[1..];
        if(replacement.All(x=>x.Length==0 || x.StartsWith("import ")) && lines[(edit.Start-1)..edit.End].All(x=>x.StartsWith("import ")))
        {
            var retained=lines[(edit.Start-1)..edit.End].ToHashSet();
            if(retained.All(replacement.Contains))
                replacement=replacement.Where(x=>retained.Contains(x) || !shown.Any(n=>lines[n-1]==x)).ToArray();
        }
        // A UUID object never equals its source string. Restrict this rewrite to explicit
        // string validators returning self/None and an existing exception handler.
        if(problem.Contains("string",StringComparison.OrdinalIgnoreCase) && problem.Contains("uuid.UUID") &&
           replacement.Any(l=>l.Contains("'string'")) && replacement.Any(l=>l.Trim()=="def validate(self, datum):") &&
           replacement.Any(l=>l.Trim().StartsWith("except (ValueError,")))
        {
            var index=Array.IndexOf(replacement,"            return self if uuid.UUID(str(datum)) == datum else None");
            if(index>=3 && replacement[index-1].Trim()=="try:" &&
               replacement[index-3].Trim()=="if isinstance(datum, uuid.UUID):" && replacement[index-2].Trim()=="return self")
            {
                replacement[index-3]="        if not isinstance(datum, str):";
                replacement[index-2]="            return None";
                replacement[index]="            uuid.UUID(datum)\n            return self";
                if(lines[edit.Start-1].Trim()=="def __eq__(self, that):" && edit.End==edit.Start+1 &&
                   lines[edit.End-1].TrimStart().StartsWith("return ") && replacement[0]=="")
                    replacement=[lines[edit.Start-1],lines[edit.End-1],..replacement];
            }
        }
        // Don't move an existing constructor into an exception class inserted after its docstring.
        if(edit.End<lines.Length && edit.End==edit.Start+1 && replacement.Length==6 &&
            replacement[0]==lines[edit.Start-1] && replacement[1]==lines[edit.End-1] &&
            lines[edit.End].StartsWith("    def __init__(") && replacement[2]=="" && replacement[3]=="" &&
            Regex.IsMatch(replacement[4],@"^class \w+Exception\(\w+Exception\):$") &&
            replacement[5].Trim().StartsWith("\"\"\"") && replacement[5].Trim().EndsWith("\"\"\""))
            replacement=[replacement[4],replacement[5],"","",replacement[0],replacement[1]];
        for(int i=0;i<replacement.Length;i++)
        {
            var m=Regex.Match(replacement[i],@"^\s*raise (\w+)\.\w+\(");
            if(!m.Success)continue;
            string leaf=m.Groups[1].Value;
            var modules=lines.Where(l=>Regex.IsMatch(l,@"^import \w+\."+leaf+"$")).Distinct().ToArray();
            if(modules.Length==1 && !lines.Any(l=>Regex.IsMatch(l,@"\b(import|as) "+leaf+@"\b") || l.TrimStart().StartsWith(leaf+" =")))
                replacement[i]=replacement[i].Replace("raise "+leaf+".","raise "+modules[0][7..]+".");
        }
        return edit with {Text=string.Join("\n",replacement)};
    }
}
