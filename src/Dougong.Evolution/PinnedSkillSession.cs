using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution;

/// <summary>A verified in-memory Skill copy and its durable session binding.</summary>
public sealed class PinnedSkillSession
{
    private readonly SkillMetadata _metadata;
    private readonly string _body;
    private readonly string _description;

    internal PinnedSkillSession(SkillSessionBinding binding, string markdown)
    {
        Binding = binding;
        (_metadata, _body) = SkillVersionStore.SplitMarkdown(markdown);
        var description = _metadata.Description ?? "";
        _description = description.Length > SkillDiscovery.DefaultDescriptionMaxLength
            ? description[..(SkillDiscovery.DefaultDescriptionMaxLength - 1)] + "…" : description;
        var summary = new SkillSummary(binding.Version.Name, _description, null, "", "evolution-snapshot",
            _metadata.ModelInvocable, _metadata.UserInvocable, Array.Empty<string>());
        CatalogText = SkillCatalogText.Render(new SkillCatalog(Array.AsReadOnly(new[] { summary })));
    }

    /// <summary>The immutable binding. Persist the same SessionId when reopening the Agent session.</summary>
    public SkillSessionBinding Binding { get; }

    /// <summary>Catalog text to append to a host's system prompt; contains no local storage paths.</summary>
    public string CatalogText { get; }

    /// <summary>Create an Agent skill tool that loads only this bound, verified in-memory version.</summary>
    /// <remarks>Register this instead of SkillTool, not alongside another tool with ID skill.</remarks>
    public IAgentTool CreateTool() => new PinnedTool(this);

    private sealed class PinnedTool(PinnedSkillSession session) : IAgentTool
    {
        public ToolDescriptor Descriptor { get; } = new SkillTool(new SkillDiscovery([])).Descriptor with
        {
            Version = "snapshot-" + session.Binding.Version.ContentHash,
            Description = "Load the session-pinned Skill by name. The version remains fixed for this session, including after activation or rollback.",
        };
        public ToolPermission DescribePermission(JsonElement arguments) => new(ToolAccess.None, true, [], [], []);
        public ToolExecutionPlan DescribeExecution(JsonElement arguments) => ToolExecutionPlan.Serial with
        {
            Reads = ["skill-snapshot:" + session.Binding.Version.Name + ":" + session.Binding.Version.ContentHash],
        };
        public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(invocation); cancellationToken.ThrowIfCancellationRequested();
            var valid = invocation.Arguments.ValueKind == JsonValueKind.Object
                && invocation.Arguments.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
                && string.Equals(name.GetString()?.Trim(), session.Binding.Version.Name, StringComparison.Ordinal)
                && session._metadata.ModelInvocable;
            var content = valid ? "<skill_content name=\"" + session.Binding.Version.Name + "\">\n"
                + session._description + "\n\n" + session._body.TrimEnd() + "\n</skill_content>" : null;
            return ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new
            {
                ok = valid, error = valid ? null : "No invocable Skill with that name is bound to this session.",
                name = valid ? session.Binding.Version.Name : null, source = valid ? "evolution-snapshot" : null,
                versionHash = valid ? session.Binding.Version.ContentHash : null, content,
            })));
        }
    }
}
