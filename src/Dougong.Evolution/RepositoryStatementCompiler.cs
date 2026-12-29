using System.Text.Json;
using System.Text.RegularExpressions;
using Dougong.Agent;

namespace Dougong.Evolution;

/// <summary>Structured wire format. Source coordinates, indentation and untouched
/// neighbours belong to the host. The block compiler performs atomic range checks.</summary>
internal sealed class RepositoryStatementCompiler
{
    private readonly RepositorySuggestion? suggestion;
    private readonly RepositoryBlockCompiler blocks;
    private readonly RepositoryEditUnits partition;
    internal string? UnitFor(string firstId)=>partition.Slices.FirstOrDefault(k=>k.Value.First==firstId).Key;
    internal string Render(string prompt)=>partition.Render(prompt);
    private readonly RepositoryOutputBudget budget;
    private readonly Dictionary<string,string> units;
    private readonly HashSet<string> headers;
    private sealed record Entry(string Signature,string BodyId,string[] Context);
    private readonly Dictionary<string,Entry> entries=new(StringComparer.Ordinal);
    internal JsonElement Schema {get;}
    internal string GuardTargets {get;}

    internal RepositoryStatementCompiler(IReadOnlyList<(string Path,int Line,string Text)> rows,
        Dictionary<string,int> targets,RepositoryOutputBudget limits,IReadOnlySet<int> documentedHeaders,RepositorySuggestion? suggestion=null,
        IReadOnlyList<SdkDeclarationScope>? allowed=null,IReadOnlySet<int>? stringRows=null)
    {
        this.suggestion=suggestion;
        blocks=new(rows,targets,limits);
        budget=limits;
        partition=new(rows,targets);
        var keys=partition.Slices.Keys.ToArray();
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
        // Entry positions refer to the first executable row. Only a proven
        // docstring or direct adjacency may separate it from its signature.
        var ids=targets.ToDictionary(p=>p.Value,p=>p.Key);
        for(int i=0;i+1<rows.Count;i++)
        {
            var row=rows[i];
            var body=rows[i+1];
            if(!row.Path.EndsWith(".py",StringComparison.Ordinal) || body.Path!=row.Path ||
               !Regex.IsMatch(row.Text,@"^\s*(?:async +)?def +\w+\(.*\).*:\s*$") ||
               body.Line!=row.Line+1 && !documentedHeaders.Contains(i+1))continue;
            if(stringRows?.Contains(i+1)==true || stringRows?.Contains(i+2)==true)continue;
            if(allowed!=null && !allowed.Any(d=>d.Path==row.Path &&
                d.StartLine<=row.Line && body.Line<=d.EndLine))continue;
            var margin=row.Text[..(row.Text.Length-row.Text.TrimStart().Length)];
            var prefix=margin+units[ids[i+1]];
            if(!body.Text.StartsWith(prefix,StringComparison.Ordinal) ||
                Regex.IsMatch(body.Text,@"^\s*(?:@|(?:(?:async +)?def|class|elif|else|except|finally|case)\b)"))continue;
            // Do not insert ahead of a potential Python docstring. Only the
            // upstream scanner can prove a hidden docstring was fully consumed.
            if(Regex.IsMatch(body.Text,@"^\s*(?:\(|[rRuUbBfF]*['""])"))continue;
            var context=new List<string>();
            for(int j=i+1;j<rows.Count && context.Count<128;j++)
            {
                var next=rows[j];
                if(next.Path!=row.Path || next.Line!=body.Line+context.Count ||
                   !next.Text.StartsWith(prefix,StringComparison.Ordinal))break;
                context.Add(next.Text[margin.Length..]);
            }
            entries.Add(ids[i+1],new(row.Text.TrimStart(),ids[i+2],context.ToArray()));
        }
        // Advertise exactly the header IDs accepted by the compiler. Source
        // text, hidden rows and history cannot add targets to this list.
        GuardTargets=string.Join(", ",entries.Keys);
        var operations=new List<string>{"replace","insert","delete",RepositoryStrategyOperation.OpName};
        if(entries.Count!=0)operations.Add("entry_guard");
        Schema=JsonSerializer.SerializeToElement(new {
            type="object",properties=new {
                edits=new {type="array",minItems=1,maxItems=limits.Edits,items=new {
                    type="object",properties=new {
                        op=new {type="string",@enum=operations},
                        target=new {type="string",@enum=keys,description="One displayed statement ID. Insert goes before it." +
                            (entries.Count==0?"":" For entry_guard choose a def ID from: "+GuardTargets)},
                        lines=new {type="array",maxItems=128,items=new {
                            type="object",properties=new {
                                depth=new {type="integer",minimum=0,maximum=12,description=(entries.Count==0?"":"For entry_guard use [0,1] (legacy [0,0] accepted). ")+"First line sets the base. Use 0 for siblings, 1 for children, 2 for grandchildren."},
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

    // A constant depth vector has no layout information. Only infer a tree
    // when source indentation is uniform and a suite requires nesting.
    // Explicitly varying depths remain authoritative, never mixed with whitespace.
    private static IEnumerable<(string Code,int Depth)> Layout(JsonElement input)
    {
        var rows=input.EnumerateArray().Select(line=>
        {
            if(!line.GetProperty("depth").TryGetInt32(out int depth) || depth<0 || depth>12)
                throw new InvalidDataException("Invalid statement depth.");
            var code=line.GetProperty("code").GetString()!;
            if(code.ReplaceLineEndings("\n").Contains('\n') || string.IsNullOrWhiteSpace(code))
                throw new InvalidDataException("Expected one nonempty source line.");
            return (Code:code,Depth:depth);
        }).ToArray();
        if(rows.Length<2 || rows.Any(r=>r.Depth!=rows[0].Depth) || !rows.Any(r=>Opens(r.Code)))
            return rows;

        var widths=rows.Select(r=>r.Code.Length-r.Code.TrimStart(' ').Length).ToArray();
        var step=widths.FirstOrDefault(w=>w>widths[0])-widths[0];
        if(step<=0)return rows;
        for(var i=0;i<rows.Length;i++)
        {
            var offset=widths[i]-widths[0];
            if(offset<0 || offset%step!=0 || offset/step>12 ||
               char.IsWhiteSpace(rows[i].Code[widths[i]]))
                throw new InvalidDataException("Ambiguous statement indentation.");
            rows[i].Depth=offset/step;
        }
        return rows;
    }

    internal RepositoryRange[] Compile(JsonElement submission)
    {
        if(ToolSchemaValidator.Validate(Schema,submission) is {} error)throw new InvalidDataException(error);
        budget.ValidateWire(submission);
        if(RepositoryStrategyOperation.TryCompile(submission,suggestion) is {} proposed)return proposed;
        var edits=new Dictionary<string,Dictionary<string,string>>(StringComparer.Ordinal);
        var inserts=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var edit in submission.GetProperty("edits").EnumerateArray())
        {
            var slice=partition.Slices[edit.GetProperty("target").GetString()!];
            var target=slice.First;
            var op=edit.GetProperty("op").GetString()!;
            if(op=="entry_guard")
            {
                // Explicit two-row operation, anchored to a proven Python entry.
                // Preserve the signature and docstring. Never infer arbitrary trees.
                if(submission.GetProperty("edits").GetArrayLength()!=1 || !entries.TryGetValue(target,out var body))
                    throw new InvalidDataException("Guard requires a visible function entry.");
                var pair=Layout(edit.GetProperty("lines")).ToArray();
                if(pair.Length!=2 || pair[0].Depth!=0 || pair[1].Depth is not (0 or 1) ||
                    pair.Any(r=> r.Code!=r.Code.Trim() ||
                    r.Code.IndexOfAny([';','#','\\'])>=0) ||
                    !Regex.IsMatch(pair[0].Code,@"^if +\S.*:$") ||
                    !Regex.IsMatch(pair[1].Code,@"^(?:raise|return)(?: +\S.*)?$"))
                    throw new InvalidDataException("Expected an if header at depth 0 and one early exit at depth 1 or 0.");
                var guard=pair[0].Code+"\n"+units[target]+pair[1].Code;
                if(!inserts.TryAdd(body.BodyId,guard))throw new InvalidDataException("Duplicate insertion.");
                continue;
            }
            var lines=new List<string>();
            // Only depth differences carry information. A constant translation
            // of a whole tree must never change its compiled source.
            int? origin=null;
            int depth=0;
            bool opens=false;
            foreach(var (raw,level) in Layout(edit.GetProperty("lines")))
            {
                origin??=level;
                var next=level-origin.Value;
                if(next<0 || (opens ? next!=depth+1 : next>depth))
                    throw new InvalidDataException("Invalid statement nesting.");
                var code=raw.Trim();
                depth=next;
                opens=Opens(code);
                lines.Add(string.Concat(Enumerable.Repeat(units[target],depth))+code);
            }
            if(op=="replace" && lines.Count>1 && entries.TryGetValue(target,out var entry))
            {
                // A signature is never rewritten implicitly. Only a complete
                // early-exit guard prefix plus verbatim original context has
                // a unique interpretation as an insertion at function entry.
                var unit=units[target];
                if(lines[0]!=entry.Signature)
                    throw new InvalidDataException("Ambiguous entry signature.");
                int end=1;
                while(end+1<lines.Count && lines[end].StartsWith(unit+"if ",StringComparison.Ordinal) &&
                      Opens(lines[end]) && lines[end+1].StartsWith(unit+unit,StringComparison.Ordinal) &&
                      Regex.IsMatch(lines[end+1][(unit.Length*2)..],@"^(?:raise|return)\b"))
                    end+=2;
                var suffix=lines.Skip(end).ToArray();
                if(end==1 || !suffix.SequenceEqual(entry.Context.Take(suffix.Length)) ||
                    lines.Skip(1).Take(end-1).SequenceEqual(entry.Context.Take(end-1)))
                    throw new InvalidDataException("Ambiguous entry context.");
                // A trailing open header was only echoed context, proven
                // byte-for-byte above. The extracted guard ends with an exit.
                opens=false;
                target=entry.BodyId;
                lines=lines.Skip(1).Take(end-1).Select(line=>line[unit.Length..]).ToList();
                op="insert";
            }
            if(opens && (op!="replace" || depth!=0 || !headers.Contains(target) || slice.First!=slice.Last))
                throw new InvalidDataException("Statement header has no body.");
            if((op=="delete")!=(lines.Count==0))throw new InvalidDataException("Invalid statement count.");
            var text=string.Join("\n",lines);
            if(op=="insert")
            {
                if(!inserts.TryAdd(target,text))throw new InvalidDataException("Duplicate insertion.");
                continue;
            }
            var result=new Dictionary<string,string>{{"op",op},{"target",target},{"text",text}};
            if(slice.Last!=target)result.Add("through",slice.Last);
            if(!edits.TryAdd(target,result))throw new InvalidDataException("Conflicting statement edits.");
        }
        // A before-insertion and a replacement occupy distinct positions even
        // when they share an anchor. Compose deterministically before lowering.
        foreach(var (target,text) in inserts)
        {
            if(edits.TryGetValue(target,out var existing))
            {
                if(existing["op"]!="replace" || headers.Contains(target))
                    throw new InvalidDataException("Incompatible insertion.");
                existing["text"]=text+"\n"+existing["text"];
            }
            else edits.Add(target,new(){{"op","insert"},{"target",target},{"text",text}});
        }
        return blocks.Compile(JsonSerializer.SerializeToElement(new {edits=edits.Values}));
    }
}
