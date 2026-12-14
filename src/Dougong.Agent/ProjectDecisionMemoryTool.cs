using System.Text.Json;

namespace Dougong.Agent;

/// <summary>Project-confined decision search, exact reads, and candidate proposals through the normal dispatcher.</summary>
public sealed class ProjectDecisionMemoryTool : IAgentTool
{
    private readonly ProjectDecisionMemoryStore _store;
    private readonly string _workspace;
    private readonly string _operation;

    /// <summary>operation is search, read, or propose. Proposals remain candidates until a host approves them.</summary>
    public ProjectDecisionMemoryTool(ProjectDecisionMemoryStore store, string workspace, string operation)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(workspace);
        _store = store;
        _workspace = workspace;
        _operation = operation;
        var (description, schema) = operation switch
        {
            "search" => ("Search enabled project decisions and return bounded historical evidence with exact revision and source references. Verify against current files. Empty results are valid.",
                """{"type":"object","properties":{"query":{"type":"string"}},"required":["query"],"additionalProperties":false}"""),
            "read" => ("Read one project decision and its original evidence excerpt. Supply revision for an exact historical citation. Historical revisions may have been superseded or revoked.",
                """{"type":"object","properties":{"decision_id":{"type":"string"},"revision":{"type":"integer","minimum":1}},"required":["decision_id"],"additionalProperties":false}"""),
            "propose" => ("Propose a project decision only when asked to remember it. Include inspected source location and excerpt. A proposal is pending, not enabled. Read the latest revision before editing an existing decision.",
                """{"type":"object","properties":{"decision_id":{"type":"string"},"expected_revision":{"type":"integer","minimum":0},"title":{"type":"string"},"decision":{"type":"string"},"rationale":{"type":"string"},"source_reference":{"type":"string"},"source_excerpt":{"type":"string"}},"required":["title","decision","rationale","source_reference","source_excerpt"],"additionalProperties":false}"""),
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };
        Descriptor = new ToolDescriptor("project_memory_" + operation, "project_memory_" + operation,
            "1", description, JsonSerializer.Deserialize<JsonElement>(schema));
    }

    /// <inheritdoc />
    public ToolDescriptor Descriptor { get; }

    /// <inheritdoc />
    public ToolPermission DescribePermission(JsonElement arguments) =>
        new(_operation == "propose" ? ToolAccess.Write : ToolAccess.Read, true, [_store.FilePath], [], []);

    /// <inheritdoc />
    public ToolExecutionPlan DescribeExecution(JsonElement arguments) => new(ToolConcurrency.WorkspaceExclusive);

    /// <inheritdoc />
    public async ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var args = invocation.Arguments;
        switch (_operation)
        {
            case "search":
                var recall = await _store.SearchAsync(_workspace, args.GetProperty("query").GetString()!,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                return new AgentToolResult(JsonSerializer.SerializeToElement(recall));
            case "read":
                var history = await _store.GetHistoryAsync(_workspace, args.GetProperty("decision_id").GetString()!,
                    cancellationToken).ConfigureAwait(false);
                var selected = args.TryGetProperty("revision", out var revision)
                    ? history.FirstOrDefault(m => m.Revision == revision.GetInt32()) : history.FirstOrDefault();
                var currentState = history.FirstOrDefault(m => m.State is not (MemoryArtifactState.Candidate or MemoryArtifactState.Approved));
                return new AgentToolResult(JsonSerializer.SerializeToElement(new
                {
                    memory = selected, latestRevision = history.FirstOrDefault()?.Revision,
                    activeRevision = currentState?.State == MemoryArtifactState.Enabled ? (int?)currentState.Revision : null,
                    historical = selected is not null && selected.Revision != history.First().Revision,
                }));
            case "propose":
                var id = args.TryGetProperty("decision_id", out var idValue)
                    ? idValue.GetString()! : "decision-" + Guid.NewGuid().ToString("N");
                var expected = args.TryGetProperty("expected_revision", out var expectedValue) ? expectedValue.GetInt32() : 0;
                var candidate = await _store.SaveAsync(_workspace, id, expected,
                    args.GetProperty("title").GetString()!, args.GetProperty("decision").GetString()!,
                    args.GetProperty("rationale").GetString()!, new DecisionMemorySource(
                        args.GetProperty("source_reference").GetString()!, args.GetProperty("source_excerpt").GetString()!),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                return new AgentToolResult(JsonSerializer.SerializeToElement(new
                {
                    memory = candidate, enabled = false, message = "候选已保存，请在桌面端项目决策记忆中审核启用。",
                }));
            default: throw new InvalidOperationException();
        }
    }
}
