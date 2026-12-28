using System.Text.Json;
using System.Text.RegularExpressions;
using Dougong.Agent;

namespace Dougong.Evolution;

/// <summary>Structured wire format. Source coordinates, indentation and untouched
/// neighbours belong to the host. The block compiler performs atomic range checks.</summary>
internal sealed class RepositoryStatementCompiler
{
    private readonly RepositoryBlockCompiler blocks;
    private readonly RepositoryOutputBudget budget;
    private readonly Dictionary<string,string> units;
    private readonly HashSet<string> headers;
    internal JsonElement Schema {get;}

    internal RepositoryStatementCompiler(IReadOnlyList<(string Path,int Line,string Text)> rows,
        Dictionary<string,int> targets,RepositoryOutputBudget limits)
    {
        blocks=new(rows,targets,limits);
        budget=limits;
        var keys=targets.Keys.ToArray();
        var widths=rows.GroupBy(r=>r.Path).ToDictionary(g=>g.Key,g=>
        {
            var widths=new List<string>();
            string? parent=null;
            foreach(var row in g)
            {
                var prefix=row.Text[..(row.Text.Length-row.Text.TrimStart().Length)];
                if(parent!=null && prefix.Length>parent.Length && prefix.StartsWith(parent,StringComparison.Ordinal))
                    widths.Add(prefix[parent.Length..]);
                parent=Opens(row.Text)?prefix:null;
            }
            return widths.GroupBy(w=>w).OrderByDescending(x=>x.Count()).ThenBy(x=>x.Key.Length)
                .FirstOrDefault()?.Key??"    ";
        });
        headers=targets.Where(t=>Opens(rows[t.Value-1].Text)).Select(t=>t.Key).ToHashSet();
        units=targets.ToDictionary(k=>k.Key,k=>widths[rows[k.Value-1].Path]);
        Schema=JsonSerializer.SerializeToElement(new {
            type="object",properties=new {
                edits=new {type="array",minItems=1,maxItems=limits.Edits,items=new {
                    type="object",properties=new {
                        op=new {type="string",@enum=new[]{"replace","insert","delete"}},
                        target=new {type="string",@enum=keys,description="Original line ID. Insert goes before it."},
                        through=new {type="string",@enum=keys,description="Optional inclusive end within the same visible segment."},
                        lines=new {type="array",maxItems=128,items=new {
                            type="object",properties=new {
                                depth=new {type="integer",minimum=0,maximum=12,description="First line sets the base. Use 0 for siblings, 1 for children, 2 for grandchildren."},
                                code=new {type="string",minLength=1,maxLength=limits.Text,description="One complete line without indentation or newline."}
                            },required=new[]{"depth","code"},additionalProperties=false
                        }}
                    },required=new[]{"op","target","lines"},additionalProperties=false
                }}
            },required=new[]{"edits"},additionalProperties=false
        });
    }

    private static bool Opens(string code)=>Regex.IsMatch(code,
        @"^\s*(?:async\s+)?(?:if|elif|else|for|while|with|try|except|finally|match|case|def|class)\b.*:\s*(?:#.*)?$");

    internal RepositoryRange[] Compile(JsonElement submission)
    {
        if(ToolSchemaValidator.Validate(Schema,submission) is {} error)throw new InvalidDataException(error);
        budget.ValidateWire(submission);
        var edits=new List<Dictionary<string,string>>();
        foreach(var edit in submission.GetProperty("edits").EnumerateArray())
        {
            var target=edit.GetProperty("target").GetString()!;
            var op=edit.GetProperty("op").GetString()!;
            var lines=new List<string>();
            // Only depth differences carry information. A constant translation
            // of a whole tree must never change its compiled source.
            int? origin=null;
            int depth=0;
            bool opens=false;
            foreach(var line in edit.GetProperty("lines").EnumerateArray())
            {
                var code=line.GetProperty("code").GetString()!;
                if(!line.GetProperty("depth").TryGetInt32(out int level) || level<0 || level>12)
                    throw new InvalidDataException("Invalid statement depth.");
                origin??=level;
                var next=level-origin.Value;
                if(next<0 || (opens ? next!=depth+1 : next>depth))
                    throw new InvalidDataException("Invalid statement nesting.");
                if(code.ReplaceLineEndings("\n").Contains('\n') || string.IsNullOrWhiteSpace(code))
                    throw new InvalidDataException("Expected one nonempty source line.");
                code=code.Trim();
                depth=next;
                opens=Opens(code);
                lines.Add(string.Concat(Enumerable.Repeat(units[target],depth))+code);
            }
            if(opens && (op!="replace" || depth!=0 || !headers.Contains(target) ||
                edit.TryGetProperty("through",out var end) && end.GetString()!=target))
                throw new InvalidDataException("Statement header has no body.");
            var result=new Dictionary<string,string>{{"op",op},{"target",target},{"text",string.Join("\n",lines)}};
            if(edit.TryGetProperty("through",out var last))result.Add("through",last.GetString()!);
            edits.Add(result);
        }
        return blocks.Compile(JsonSerializer.SerializeToElement(new {edits}));
    }
}
