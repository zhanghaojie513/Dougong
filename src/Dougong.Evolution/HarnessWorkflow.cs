using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dougong.Agent;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution;

/// <summary>Declarative execution hooks. Tool results require separate per-turn host authorization.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HarnessWorkflowPolicy(string? FirstTool = null, string? ResultTool = null,
    bool SuppressSuccessfulRepeats = false, string? AfterToolInstruction = null)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public HarnessGrouping? Grouping { get; init; }

    internal static HarnessWorkflowPolicy Read(HarnessBundle bundle)
    {
        var assets = bundle.Assets.Where(a => a.Kind == HarnessAssetKind.Workflow).ToArray();
        if (assets.Length == 0) return new();
        if (assets.Length != 1) throw new InvalidDataException("Multiple workflows.");
        var rule = HarnessBundleRules.Policy<HarnessWorkflowPolicy>(bundle,HarnessAssetKind.Workflow);
        var allowed = HarnessBundleRules.Policy<HarnessToolPolicy>(bundle,HarnessAssetKind.ToolPolicy).AllowedToolIds;
        if(rule.Grouping is {} grouping)
        {
            grouping.Validate();
            if(allowed.Count!=0 || rule.ResultTool!=null || rule.FirstTool!=null)
                throw new InvalidDataException("Grouping requires a tool-free workflow.");
        }
        if (rule.AfterToolInstruction?.Length > 1024 ||
            new[]{rule.FirstTool,rule.ResultTool}.Any(id => id != null && !allowed.Contains(id)))
            throw new InvalidDataException("Workflow outside tool policy or instruction bounds.");
        return rule;
    }
}

public sealed record HarnessToolTrace(string ToolId, string InvocationId, ToolCallOutcome Outcome, string? ContentHash);
public sealed record HarnessRunTrace(int Requests, IReadOnlyList<HarnessToolTrace> Calls, string NativeHash,
    string OutputHash, AgentRunOutcome Outcome, string? ProjectedTool);
public sealed record HarnessWorkflowResult(string NativeText, string Output, HarnessRunTrace Trace);

public static class HarnessWorkflow
{
    /// <summary>Keep the native transcript intact. The host separately authorizes any lossless machine output.</summary>
    public static async Task<HarnessWorkflowResult> RunWorkflowAsync(this PinnedHarnessSession session,
        AgentRunRequest request, IChatClient client, IEnumerable<IAgentTool> tools, IToolApprover approver,
        Func<ToolDispatchResult,bool>? authorizeOutput = null, IAgentStore? store = null,
        string? hostSystemPrompt = null, Action<AgentEvent>? observe = null, CancellationToken ct = default)
    {
        if (request.SessionId != session.Binding.SessionId) throw new InvalidDataException("Session binding mismatch.");
        var rule = HarnessWorkflowPolicy.Read(session.Bundle);
        if (rule.ResultTool != null && authorizeOutput == null) throw new InvalidOperationException("Output authorization required.");
        var grouped=request.History.Count==0 ? rule.Grouping?.Project(request.UserInput) : null;
        if(grouped!=null)
            hostSystemPrompt=(hostSystemPrompt+"\nThe host has computed all groups for delivery. Only acknowledge briefly.").Trim();
        var gate = new Gate(rule);
        var bound = new WorkflowClient(client,gate);
        var runtime = session.CreateCore(bound, tools, approver, store, hostSystemPrompt, t=>new Guard(t,gate));
        var calls = new List<HarnessToolTrace>();
        var text = new StringBuilder();
        AgentRunOutcome? outcome = null;
        string? projection = null;
        int matches = 0;
        await foreach (var e in runtime.RunAsync(request,ct))
        {
            observe?.Invoke(e);
            switch (e)
            {
                case AgentEvent.TextDelta delta: text.Append(delta.Text); break;
                case AgentEvent.ToolCallCompleted(var r):
                    text.Clear();
                    string? payload = r.Result?.Content.GetRawText();
                    calls.Add(new(r.ToolId,r.InvocationId,r.Outcome,payload == null ? null : Hash(payload)));
                    if (r.ToolId == rule.ResultTool) matches++;
                    gate.Finish(r);
                    if (r.Outcome == ToolCallOutcome.Succeeded)
                    {
                        if (r.ToolId == rule.ResultTool && payload != null && authorizeOutput!(r))
                        {
                            projection = payload;
                            if (matches == 1 && calls.All(c => c.Outcome == ToolCallOutcome.Succeeded))
                                gate.ReceiptId = r.InvocationId;
                        }
                    }
                    break;
                case AgentEvent.RunFinished end: outcome = end.Outcome; break;
            }
        }
        if (outcome == null) throw new InvalidDataException("Missing terminal outcome.");
        var native = text.ToString();
        var project = projection != null && matches == 1 && outcome == AgentRunOutcome.Completed &&
            calls.All(c => c.Outcome == ToolCallOutcome.Succeeded);
        var output = grouped!=null && outcome==AgentRunOutcome.Completed && calls.Count==0 ? grouped : project ? projection! : native;
        return new(native,output,new(bound.Requests,calls.AsReadOnly(),Hash(native),Hash(output),outcome.Value,project ? rule.ResultTool : null));
    }

    private static string Hash(string value) => HarnessFiles.Hash(Encoding.UTF8.GetBytes(value));

    private sealed class Gate(HarnessWorkflowPolicy policy)
    {
        internal HashSet<string> Done { get; } = new(StringComparer.Ordinal);
        private readonly HashSet<string> pending = new(StringComparer.Ordinal);
        internal void Finish(ToolDispatchResult r)
        {
            lock(Done)
            {
                pending.Remove(r.ToolId);
                if (r.Outcome == ToolCallOutcome.Succeeded) Done.Add(r.ToolId);
            }
        }
        internal bool Begin(string id)
        {
            lock(Done) return Allowed(id) && (!policy.SuppressSuccessfulRepeats || pending.Add(id));
        }
        internal string? ReceiptId;
        internal string? Hint => Done.Count > 0 ? policy.AfterToolInstruction : null;
        internal bool Allowed(string id) =>
            (policy.FirstTool == null || Done.Contains(policy.FirstTool) || id == policy.FirstTool)
            && (!policy.SuppressSuccessfulRepeats || !Done.Contains(id));
    }

    private sealed class Guard(IAgentTool tool, Gate gate) : IAgentTool
    {
        public ToolDescriptor Descriptor => tool.Descriptor;
        public ToolPermission DescribePermission(JsonElement args) => tool.DescribePermission(args);
        public ToolExecutionPlan DescribeExecution(JsonElement args) => tool.DescribeExecution(args);
        public IReadOnlyList<string> DescribeFileDependencies(JsonElement args) => tool.DescribeFileDependencies(args);
        public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation call, CancellationToken ct) =>
            gate.Begin(Descriptor.Id) ? tool.ExecuteAsync(call,ct) :
                throw new InvalidOperationException("Workflow denied this action.");
    }

    private sealed class WorkflowClient(IChatClient inner,Gate gate) : DelegatingChatClient(inner)
    {
        internal int Requests;
        public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options=null, CancellationToken cancellationToken=default)
        {
            Requests++;
            var copy = options?.Clone() ?? new();
            copy.Attach(options.ReadToolDeclarations().Where(t=>gate.Allowed(t.Id)).ToArray());
            // Only substitute a receipt in the outbound projection for this turn.
            // The native store and the exact host-authorized result remain unchanged.
            if (gate.ReceiptId is { } id)
            {
                const string receipt = "Host captured the complete JSON for direct delivery. Acknowledge briefly.";
                var view=messages.ToArray();
                var index=Array.FindLastIndex(view,m=>m.Role==ChatRole.Tool &&
                    m.Contents.OfType<FunctionResultContent>().Any(f=>f.CallId==id));
                if(index>=0) view[index]=new ChatMessage(ChatRole.Tool,
                    [new TextContent(receipt),new FunctionResultContent(id,receipt)])
                    { AdditionalProperties=view[index].AdditionalProperties };
                messages=view;
            }
            if (gate.Hint is { Length: >0 } hint) messages=messages.Append(new ChatMessage(ChatRole.User,hint));
            return base.GetStreamingResponseAsync(messages,copy,cancellationToken);
        }
    }
}
