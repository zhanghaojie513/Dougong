using System.Text.Json;
using System.Text.RegularExpressions;
using Dougong.Agent;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution;

/// <summary>An atomic application bundle. Executable assets reference separately verified packages by hash.</summary>
public sealed record HarnessBundle(string Name, IReadOnlyList<HarnessAssetChange> Assets);
public sealed record HarnessBundleVersion(string Name, string ContentHash, int ByteLength);
public sealed record HarnessBundleActivation(long Revision, HarnessBundleVersion Version,
    HarnessBundleVersion? PreviousVersion, string Reason, DateTimeOffset ChangedAt);
public sealed record HarnessBundleBinding(string SessionId, HarnessBundleVersion Version, long ActivationRevision);
public sealed record HarnessContextPolicy(int ContextWindowTokens, int MaximumOutputTokens);
public sealed record HarnessToolPolicy(IReadOnlyList<string> AllowedToolIds);
public sealed record HarnessCompletionPolicy(IReadOnlyList<string> RequiredChecks);
public sealed record HarnessCheckResult(string Name, bool Passed, string EvidenceId);

/// <summary>A pinned bundle loaded as a unit. Its policy/tool/prompt configuration cannot drift after activation.</summary>
public sealed class PinnedHarnessSession
{
    public HarnessBundleBinding Binding { get; }
    public HarnessBundle Bundle { get; }
    public HarnessContextPolicy Context { get; }
    public HarnessToolPolicy Tools { get; }
    public HarnessCompletionPolicy Completion { get; }
    public HarnessExtensionReference? ExecutionExtension { get; }
    internal PinnedHarnessSession(HarnessBundleBinding binding, HarnessBundle bundle)
    {
        Binding = binding; Bundle = HarnessBundleRules.Freeze(bundle);
        Context = HarnessBundleRules.Policy<HarnessContextPolicy>(Bundle, HarnessAssetKind.ContextPolicy);
        var tools = HarnessBundleRules.Policy<HarnessToolPolicy>(Bundle, HarnessAssetKind.ToolPolicy);
        Tools = tools with { AllowedToolIds = Array.AsReadOnly(tools.AllowedToolIds.ToArray()) };
        var completion = HarnessBundleRules.Policy<HarnessCompletionPolicy>(Bundle, HarnessAssetKind.CompletionCheck);
        Completion = completion with { RequiredChecks = Array.AsReadOnly(completion.RequiredChecks.ToArray()) };
        var executable = Bundle.Assets.SingleOrDefault(a => a.Kind == HarnessAssetKind.ExecutionExtension);
        ExecutionExtension = executable is null ? null : JsonSerializer.Deserialize<HarnessExtensionReference>(executable.Content, HarnessBundleRules.Json);
    }

    /// <summary>Creates a real Agent configured from the complete pinned bundle. The caller owns the chat client.</summary>
    public LoopAgentRuntime CreateRuntime(IChatClient client, IEnumerable<IAgentTool> availableTools,
        IToolApprover approver, IAgentStore? store = null, string? hostSystemPrompt = null)
    {
        ArgumentNullException.ThrowIfNull(client); ArgumentNullException.ThrowIfNull(availableTools); ArgumentNullException.ThrowIfNull(approver);
        if (Bundle.Assets.Any(a => a.Kind == HarnessAssetKind.Workflow))
            throw new InvalidOperationException("Use RunWorkflowAsync for a bundle with an execution policy.");
        return CreateCore(client, availableTools, approver, store, hostSystemPrompt);
    }

    internal LoopAgentRuntime CreateCore(IChatClient client, IEnumerable<IAgentTool> availableTools,
        IToolApprover approver, IAgentStore? store, string? hostSystemPrompt, Func<IAgentTool, IAgentTool>? decorate = null,
        IReadOnlyList<IToolInterceptor>? interceptors = null,
        Func<AgentRunRequest, CancellationToken, ValueTask<string?>>? userContext = null)
    {
        var dispatcher = new ToolDispatcher(approver, sessionId: Binding.SessionId, store: store);
        if (interceptors is { Count: > 0 })
            dispatcher.Interceptors = interceptors.ToArray();
        var allowed = Tools.AllowedToolIds.ToHashSet(StringComparer.Ordinal);
        foreach (var tool in availableTools)
        {
            if (tool.Descriptor.Id == "skill" && Bundle.Assets.Any(a => a.Kind == HarnessAssetKind.Skill))
                throw new ArgumentException("Do not also supply a mutable Skill tool for a pinned bundle.", nameof(availableTools));
            if (allowed.Contains(tool.Descriptor.Id)) dispatcher.Register(decorate?.Invoke(tool) ?? tool);
        }
        var skills = Bundle.Assets.Where(a => a.Kind == HarnessAssetKind.Skill).ToArray();
        if (skills.Length > 0 && allowed.Contains("skill"))
        {
            var skill = new BundleSkillTool(skills, Binding.Version.ContentHash);
            dispatcher.Register(decorate?.Invoke(skill) ?? skill);
        }
        var prompt = string.Join("\n\n", new[] { hostSystemPrompt }.Concat(Bundle.Assets.Where(a => a.Kind == HarnessAssetKind.SystemPrompt).Select(a => a.Content)).Where(s => !string.IsNullOrWhiteSpace(s)));
        if (skills.Length > 0 && allowed.Contains("skill"))
        {
            var summaries = skills.Select(a =>
            {
                var (m, _) = SkillVersionStore.SplitMarkdown(a.Content);
                return new SkillSummary(m.Name!, m.Description!, null, "", "pinned-bundle", m.ModelInvocable, m.UserInvocable, []);
            }).ToArray();
            prompt += "\n" + SkillCatalogText.Render(new SkillCatalog(Array.AsReadOnly(summaries)));
        }
        return new LoopAgentRuntime(new OutputBoundClient(client, Context.MaximumOutputTokens), dispatcher,
            store is null ? null : new FixedStoreAccessor(store), limits: new ContextLimits
            { ContextWindowTokens = Context.ContextWindowTokens, RequestOutputReserve = Context.MaximumOutputTokens })
        {
            SystemPrompt = prompt,
            UserContext = userContext
        };
    }

    /// <summary>Host acceptance is separate from native Agent completion. Missing/duplicate/unproven checks fail.</summary>
    public bool AcceptCompletion(AgentRunOutcome nativeOutcome, IReadOnlyList<HarnessCheckResult> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        return nativeOutcome == AgentRunOutcome.Completed && checks.All(c => c is not null && c.Passed && !string.IsNullOrWhiteSpace(c.EvidenceId))
            && checks.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count() == checks.Count
            && Completion.RequiredChecks.All(id => checks.Any(c => c.Name == id && c.Passed && !string.IsNullOrWhiteSpace(c.EvidenceId)));
    }

    private sealed class OutputBoundClient(IChatClient inner, int maximum) : IChatClient
    {
        private ChatOptions Bound(ChatOptions? options) { var copy = options?.Clone() ?? new(); copy.MaxOutputTokens = Math.Min(copy.MaxOutputTokens ?? maximum, maximum); return copy; }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => inner.GetResponseAsync(messages, Bound(options), cancellationToken);
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => inner.GetStreamingResponseAsync(messages, Bound(options), cancellationToken);
        public object? GetService(Type type, object? key = null) => inner.GetService(type, key);
        public void Dispose() { } // caller owns inner
    }
    private sealed class BundleSkillTool(HarnessAssetChange[] assets, string hash) : IAgentTool
    {
        public ToolDescriptor Descriptor { get; } = new SkillTool(new SkillDiscovery([])).Descriptor with { Version = "bundle-" + hash };
        public ToolPermission DescribePermission(JsonElement args) => new(ToolAccess.None, true, [], [], []);
        public ToolExecutionPlan DescribeExecution(JsonElement args) => ToolExecutionPlan.Serial;
        public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var name = invocation.Arguments.ValueKind == JsonValueKind.Object && invocation.Arguments.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            var asset = assets.SingleOrDefault(a => SkillVersionStore.SplitMarkdown(a.Content).Metadata.Name == name);
            var metadata = asset is null ? null : SkillVersionStore.SplitMarkdown(asset.Content).Metadata;
            var ok = metadata?.ModelInvocable == true;
            return ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new { ok, name,
                content = ok ? "<skill_content name=\"" + name + "\">\n" + SkillVersionStore.SplitMarkdown(asset!.Content).Content + "\n</skill_content>" : null,
                versionHash = hash, error = ok ? null : "No invocable Skill in the pinned bundle." })));
        }
    }
}

internal static class HarnessBundleRules
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Regex Name = new("\\A[a-z0-9]+(?:-[a-z0-9]+)*\\z", RegexOptions.CultureInvariant);
    internal static void CheckName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Length > 64 || !Name.IsMatch(name) || name is "con" or "prn" or "aux" or "nul"
            || name.Length == 4 && (name.StartsWith("com", StringComparison.Ordinal) || name.StartsWith("lpt", StringComparison.Ordinal)) && name[3] is >= '1' and <= '9')
            throw new ArgumentException("Require a portable kebab-case bundle name.");
    }
    internal static T Policy<T>(HarnessBundle bundle, HarnessAssetKind kind) =>
        JsonSerializer.Deserialize<T>(bundle.Assets.Single(a => a.Kind == kind).Content, Json) ?? throw new InvalidDataException("Missing bundle policy.");
    internal static HarnessBundle Freeze(HarnessBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle); CheckName(bundle.Name); ArgumentNullException.ThrowIfNull(bundle.Assets);
        var assets = bundle.Assets.ToArray();
        if (assets.Length is < 3 or > 32 || assets.Any(a => a is null || !Enum.IsDefined(a.Kind) || a.Kind == HarnessAssetKind.SdkPatch
            || string.IsNullOrWhiteSpace(a.Target) || a.Target.Length > 128 || string.IsNullOrWhiteSpace(a.Content) || a.Content.Length > 65536)
            || assets.Select(a => (a.Kind, a.Target)).Distinct().Count() != assets.Length) throw new InvalidDataException("Invalid bundle assets.");
        foreach (var kind in new[] { HarnessAssetKind.ContextPolicy, HarnessAssetKind.ToolPolicy, HarnessAssetKind.CompletionCheck })
            if (assets.Count(a => a.Kind == kind) != 1) throw new InvalidDataException("Require exactly one context, tool and completion policy.");
        var frozen = new HarnessBundle(bundle.Name, Array.AsReadOnly(assets.OrderBy(a => a.Kind).ThenBy(a => a.Target, StringComparer.Ordinal).ToArray()));
        var context = Policy<HarnessContextPolicy>(frozen, HarnessAssetKind.ContextPolicy);
        if (context.MaximumOutputTokens is < 1 or > 32768 || context.ContextWindowTokens <= context.MaximumOutputTokens || context.ContextWindowTokens > 2_000_000)
            throw new InvalidDataException("Invalid context policy.");
        void Ids(IReadOnlyList<string> ids, bool nonempty)
        {
            if (ids is null || ids.Count > 128 || nonempty && ids.Count == 0 || ids.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 256)
                || ids.Distinct(StringComparer.Ordinal).Count() != ids.Count) throw new InvalidDataException("Invalid policy identifiers.");
        }
        Ids(Policy<HarnessToolPolicy>(frozen, HarnessAssetKind.ToolPolicy).AllowedToolIds, false);
        Ids(Policy<HarnessCompletionPolicy>(frozen, HarnessAssetKind.CompletionCheck).RequiredChecks, true);
        if (assets.Count(a => a.Kind == HarnessAssetKind.ExecutionExtension) > 1) throw new InvalidDataException("At most one execution extension.");
        foreach (var asset in assets.Where(a => a.Kind == HarnessAssetKind.ExecutionExtension))
        {
            var reference = JsonSerializer.Deserialize<HarnessExtensionReference>(asset.Content, Json) ?? throw new InvalidDataException("Missing extension reference.");
            HarnessExtensionPackages.ValidateReference(reference);
        }
        HarnessWorkflowPolicy.Read(frozen);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var asset in assets.Where(a => a.Kind == HarnessAssetKind.Skill))
        {
            var (metadata, body) = SkillVersionStore.SplitMarkdown(asset.Content);
            if (string.IsNullOrWhiteSpace(metadata.Name) || string.IsNullOrWhiteSpace(metadata.Description) || string.IsNullOrWhiteSpace(body) || !names.Add(metadata.Name))
                throw new InvalidDataException("Invalid or duplicate bundled Skill.");
        }
        return frozen;
    }
}
