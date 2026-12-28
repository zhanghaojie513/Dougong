using System.Text.Json;
using System.Text.RegularExpressions;
using Dougong.Agent;

namespace Dougong.Evolution;

/// <summary>Compile one atomic submission against the original visible coordinates.
/// The model supplies complete statements. Only the host owns the surrounding text.</summary>
internal sealed class RepositoryBlockCompiler
{
    private readonly (string Path,int Line,string Text)[] rows;
    private readonly Dictionary<string,int> ids;
    private readonly RepositoryOutputBudget budget;
    internal JsonElement Schema {get;}
    private static readonly Regex Declaration=new(@"^\s*(?:@|(?:(?:export|default|async) +)*(?:class|def|function)\b)");
    private static readonly Regex Continuation=new(@"^\s*(?:elif|else|except|finally|case)\b");

    internal RepositoryBlockCompiler(IEnumerable<(string Path,int Line,string Text)> visible,
        Dictionary<string,int> targets,RepositoryOutputBudget limits)
    {
        rows=visible.ToArray();
        ids=new(targets,StringComparer.Ordinal);
        budget=limits;
        var keys=ids.Keys.ToArray();
        Schema=JsonSerializer.SerializeToElement(new {
            type="object",properties=new {
                edits=new {type="array",minItems=1,maxItems=budget.Edits,items=new {
                    type="object",properties=new {
                        op=new {type="string",@enum=new[]{"replace","insert","delete"}},
                        target=new {type="string",@enum=keys,description="First original line ID. Insert goes before it."},
                        through=new {type="string",@enum=keys,description="Optional last original line ID inclusive, only for a multi-line span."},
                        text=new {type="string",maxLength=budget.Text,description="Complete source statements starting at column zero, with relative indentation. Empty only for delete."}
                    },required=new[]{"op","target","text"},additionalProperties=false
                }}
            },required=new[]{"edits"},additionalProperties=false
        });
    }

    internal RepositoryRange[] Compile(JsonElement submission)
    {
        if(ToolSchemaValidator.Validate(Schema,submission) is {} error)throw new InvalidDataException(error);
        budget.Validate(submission);
        var used=new HashSet<int>();
        var result=new List<RepositoryRange>();
        foreach(var edit in submission.GetProperty("edits").EnumerateArray())
        {
            int Resolve(JsonElement id)=>ids.TryGetValue(id.GetString()!,out var value)
                ?value-1:throw new InvalidDataException("Unknown source target.");
            var start=Resolve(edit.GetProperty("target"));
            var end=edit.TryGetProperty("through",out var last)?Resolve(last):start;
            var op=edit.GetProperty("op").GetString();
            var first=rows[start];
            var insert=op=="insert";
            if(end<start || (insert && end!=start))throw new InvalidDataException("Invalid edit interval.");
            for(int i=start;i<=end;i++)
            {
                if(!used.Add(i) || rows[i].Path!=first.Path || rows[i].Line-first.Line!=i-start)
                    throw new InvalidDataException("Overlapping or non-contiguous edits.");
                if(Declaration.IsMatch(rows[i].Text) && (insert || end!=start || op=="delete"))
                    throw new InvalidDataException("Cannot span or displace a declaration.");
            }
            var text=edit.GetProperty("text").GetString()!.ReplaceLineEndings("\n").TrimEnd('\n');
            if((op=="delete")!=(text.Length==0) || text.Contains('\0'))
                throw new InvalidDataException("Invalid source for this operation.");
            if(text.Length>0)
            {
                var block=text.Split('\n');
                if(Declaration.IsMatch(first.Text) && block.Length!=1 || insert && Continuation.IsMatch(first.Text))
                    throw new InvalidDataException("Invalid statement boundary.");
                var indent=Prefix(first.Text);
                var prefix=Prefix(block[0]);
                if(string.IsNullOrWhiteSpace(block[0]) || prefix.Length>0 && prefix!=indent)
                    throw new InvalidDataException("Ambiguous initial indentation.");
                for(int i=0;i<block.Length;i++)
                {
                    if(string.IsNullOrWhiteSpace(block[i])){block[i]="";continue;}
                    if(!block[i].StartsWith(prefix,StringComparison.Ordinal) ||
                       Prefix(block[i][prefix.Length..]).Contains('\t'))
                        throw new InvalidDataException("Block escapes its anchor.");
                    block[i]=indent+block[i][prefix.Length..].TrimEnd();
                }
                if(insert && block.Contains(first.Text))
                    throw new InvalidDataException("Insertion repeats its anchor.");
                text=string.Join("\n",block)+(insert?"\n"+first.Text:"");
                if(text==string.Join("\n",rows[start..(end+1)].Select(r=>r.Text)))
                    throw new InvalidDataException("Unchanged edit.");
            }
            result.Add(new(first.Path,first.Line,rows[end].Line,text));
        }
        return result.OrderBy(e=>e.Path,StringComparer.Ordinal).ThenBy(e=>e.Start).ToArray();
    }

    private static string Prefix(string text)=>text[..(text.Length-text.TrimStart().Length)];
}
