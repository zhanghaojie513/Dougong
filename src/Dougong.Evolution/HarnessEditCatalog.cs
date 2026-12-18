using System.Text;
using System.Text.Json;
using Dougong.Agent;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution;

/// <summary>One host-authorized, single-line refactoring. File is a label, never a filesystem path.</summary>
public sealed record HarnessEditCase(string File, int Line, string Instruction, string Source, string ExpectedSha256)
{
    // Optional independent review oracle, never included in the task or initial tool context.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ReviewLine { get; init; }
}

/// <summary>Frozen read-only inputs. Each attempt gets a new in-memory editor, never a shell or workspace handle.</summary>
public sealed class HarnessEditCatalog
{
    private readonly Dictionary<string,HarnessEditCase> cases = new(StringComparer.Ordinal);
    public string Digest { get; }
    internal const string Read = "inspect_line", Stage = "stage_edit";
    internal static string Hash(string text) => HarnessFiles.Hash(Encoding.UTF8.GetBytes(text));
    public HarnessEditCatalog(IEnumerable<HarnessEditCase> inputs)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = new HashSet<string>();
        var targets = new HashSet<string>();
        foreach (var item in inputs)
        {
            if (cases.Count >= 256 || string.IsNullOrWhiteSpace(item.File) || item.File.Length > 256 ||
                item.File.Any(char.IsControl) || string.IsNullOrWhiteSpace(item.Instruction) || item.Instruction.Length > 1024 ||
                string.IsNullOrWhiteSpace(item.Source) || item.Source.Length > 524288 ||
                item.ExpectedSha256 is not {Length:64} || !item.ExpectedSha256.All(char.IsAsciiHexDigit) ||
                !names.Add(item.File) || !sources.Add(Hash(item.Source)) || !targets.Add(item.ExpectedSha256.ToUpperInvariant()) ||
                Hash(item.Source).Equals(item.ExpectedSha256,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid or overlapping edit case.");
            var lines = item.Source.Split('\n');
            if (item.Line < 1 || item.Line > lines.Length || lines[item.Line-1].Length is 0 or > 1024)
                throw new InvalidDataException("Invalid line.");
            if (item.ReviewLine is { } review)
            {
                if (review.Length > 2048 || review.Contains('\n') || review.Contains('\r')) throw new InvalidDataException();
                var line = lines[item.Line-1];
                lines[item.Line-1] = review + (line.EndsWith('\r') ? "\r" : "");
                if (!Hash(string.Join("\n",lines)).Equals(item.ExpectedSha256,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Review line does not reproduce approved file hash.");
            }
            cases.Add(Hash(item.File),item with {ExpectedSha256=item.ExpectedSha256.ToUpperInvariant()});
        }
        if (cases.Count == 0 || sources.Overlaps(targets)) throw new InvalidDataException("Empty or overlapping snapshots.");
        Digest = HarnessFiles.Hash(JsonSerializer.SerializeToUtf8Bytes(cases,HarnessBundleRules.Json));
    }

    public HarnessExample Example(string file)
    {
        var key = Hash(file);
        var c = cases[key];
        var prompt = $"Modify {c.File} at line {c.Line}. {c.Instruction} Inspect the target, stage one replacement, " +
            "then return the complete stage_edit success receipt verbatim as raw JSON, without any Markdown or explanation.";
        return new(key,prompt,Receipt(c,c.ExpectedSha256,c.ReviewLine).GetRawText());
    }

    private static JsonElement Receipt(HarnessEditCase c,string after,string? replacement)
    {
        if (c.ReviewLine == null)
            return JsonSerializer.SerializeToElement(new {file=c.File,line=c.Line,before=Hash(c.Source),after});
        var removed=c.Source.Split('\n')[c.Line-1].TrimEnd('\r');
        return JsonSerializer.SerializeToElement(new {file=c.File,line=c.Line,before=Hash(c.Source),after,removed,added=replacement});
    }

    internal Editor Start(HarnessExample task)
    {
        var c = cases[task.Key];
        if (Example(c.File) != task) throw new InvalidDataException("Unregistered edit.");
        return new(c);
    }

    public Task<HarnessService> OpenAsync(string root,string config,IChatClient model,
        Func<UsageDetails,HarnessResourceUsage> meter,CancellationToken ct=default)
    {
        var baseline = new HarnessBundle("code-edit", [
            new(HarnessAssetKind.SystemPrompt,"main","You are a software developer. Use the provided tools to implement the requested change in the isolated snapshot. Follow the requested output format."),
            new(HarnessAssetKind.ContextPolicy,"context",JsonSerializer.Serialize(new HarnessContextPolicy(128000,8192))),
            new(HarnessAssetKind.ToolPolicy,"tools",JsonSerializer.Serialize(new HarnessToolPolicy([Read,Stage]))),
            new(HarnessAssetKind.CompletionCheck,"checks",JsonSerializer.Serialize(new HarnessCompletionPolicy(["json","reference","source"])))]);
        const string goal = "Require one exact byte-for-byte JSON object from stage_edit, no reformatting. " +
            "Use comparison exact and requireJson true. No fixed required fields. Host also verifies the independently pinned full-file SHA256. " +
            "Only lossless delivery of the verified stage_edit receipt is authorized.";
        const string a = "{\"ok\":true}";
        return HarnessService.OpenAsync(new HarnessServiceOptions(root,Hash(config+Digest),goal,baseline,
            new(a,[],["{ \"ok\": true }","{}","bad"]),Stage) { Edits=this },model,meter,_=>[],new Approval(),ct);
    }

    private sealed class Approval : IToolApprover
    {
        public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest r,CancellationToken ct=default) =>
            ValueTask.FromResult(r.Tool.Id is Read or Stage && r.Permission.Access == ToolAccess.None
                ? ToolApprovalDecision.Allow() : ToolApprovalDecision.Deny("Outside isolated editor."));
    }

    internal sealed class Editor(HarnessEditCase item)
    {
        private readonly string[] lines = item.Source.Split('\n');
        private bool inspected;
        public int Rejections { get; private set; }
        internal string? Staged { get; private set; }
        internal IAgentTool[] Tools => [new Tool(this,Read),new Tool(this,Stage)];
        internal bool Verified => Staged != null && Hash(Staged)==item.ExpectedSha256;
        private AgentToolResult Run(string id,JsonElement args)
        {
            var index = item.Line-1;
            var original = lines[index].TrimEnd('\r');
            if (Staged != null) throw new InvalidOperationException("Snapshot already sealed.");
            if (id == Read)
            {
                inspected=true;
                return new(JsonSerializer.SerializeToElement(new {line=item.Line,target=original.TrimStart(),
                    before=index>0?lines[index-1].Trim()[..Math.Min(256,lines[index-1].Trim().Length)]:"",
                    after=index+1<lines.Length?lines[index+1].Trim()[..Math.Min(256,lines[index+1].Trim().Length)]:""}));
            }
            if (!inspected || Rejections>=2) throw new InvalidOperationException("Inspect first. At most two rejected proposals.");
            var replacement = args.GetProperty("replacement").GetString() ?? "";
            if (replacement.Length is 0 or > 2048 || replacement.Contains('\n') || replacement.Contains('\r'))
                throw new InvalidDataException("Expected a single line.");
            var copy = (string[])lines.Clone();
            copy[index] = original[..(original.Length-original.TrimStart().Length)] + replacement.Trim() +
                (lines[index].EndsWith('\r') ? "\r" : "");
            var candidate = string.Join("\n",copy);
            var hash = Hash(candidate);
            if (hash!=item.ExpectedSha256)
            {
                Rejections++;
                return new(JsonSerializer.SerializeToElement(new { rejected=true,unchanged=true,target=original.TrimStart(),
                    reason="Snapshot check failed. Correct the replacement using the original line. Preserve identifiers and punctuation." }));
            }
            Staged=candidate;
            return new(Receipt(item,hash,copy[index].TrimEnd('\r')));
        }

        private sealed class Tool(Editor editor,string id) : IAgentTool
        {
            public ToolDescriptor Descriptor { get; } = new(id,id,"1.0",id==Read ?
                "Inspect the assigned line and surrounding context before editing." :
                "Stage the full replacement line without indentation. Return verified receipt or a rejection with unchanged source.",
                JsonSerializer.Deserialize<JsonElement>(id==Read ?
                    """{"type":"object","properties":{},"additionalProperties":false}""" :
                    """{"type":"object","properties":{"replacement":{"type":"string"}},"required":["replacement"],"additionalProperties":false}"""));
            public ToolPermission DescribePermission(JsonElement args) => new(ToolAccess.None,true,[],[],[]);
            public ToolExecutionPlan DescribeExecution(JsonElement args) => new(ToolConcurrency.Serial);
            public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation call,CancellationToken ct=default)
            {
                ct.ThrowIfCancellationRequested();
                return ValueTask.FromResult(editor.Run(id,call.Arguments));
            }
        }
    }
}
