using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text;
using Dougong.Agent;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution;

/// <summary>Supported executable Harness extension package contracts.</summary>
public static class HarnessExtensionContracts
{
    public const string SubmissionContinuation = "submission-continuation.v1";
    public const string AgentPlugin = "agent-plugin.v1";
}

/// <summary>Session and immutable version metadata supplied to a loaded <see cref="IHarnessAgentPlugin"/>.</summary>
public sealed record HarnessPluginContext(
    string SessionId,
    string BundleName,
    string BundleHash,
    string ExtensionPackageHash);

/// <summary>
/// General executable Harness extension loaded inside a collectible <see cref="AssemblyLoadContext"/>.
/// Contributes tools (still gated by <see cref="HarnessToolPolicy"/>), pre-execution tool interceptors,
/// dynamic per-turn user context, and completion checks without bypassing host approvals or budgets.
/// </summary>
public interface IHarnessAgentPlugin
{
    string Name { get; }

    IReadOnlyList<IAgentTool> CreateTools(HarnessPluginContext context) => [];

    IReadOnlyList<IToolInterceptor> CreateInterceptors(HarnessPluginContext context) => [];

    Func<AgentRunRequest, CancellationToken, ValueTask<string?>>? CreateUserContextProvider(HarnessPluginContext context) => null;

    Task<IReadOnlyList<HarnessCheckResult>> EvaluateCompletionAsync(
        HarnessPluginContext context,
        AgentRunRequest request,
        AgentRunOutcome nativeOutcome,
        string nativeText,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<HarnessCheckResult>>([]);
}

/// <summary>
/// A verified <c>agent-plugin.v1</c> extension loaded inside a collectible <see cref="AssemblyLoadContext"/>.
/// Disposing unloads the context and removes extracted temporary files.
/// </summary>
public sealed class LoadedHarnessPlugin : IAsyncDisposable
{
    private PluginLoadContext? _loadContext;
    private IHarnessAgentPlugin? _plugin;
    private readonly string _extractDirectory;
    private bool _disposed;

    public HarnessExtensionReference Reference { get; }
    public HarnessExtensionManifest Manifest { get; }
    public IHarnessAgentPlugin Plugin => _disposed || _plugin is null
        ? throw new ObjectDisposedException(nameof(LoadedHarnessPlugin))
        : _plugin;

    internal WeakReference LoadContextWeakRef { get; }

    private LoadedHarnessPlugin(
        HarnessExtensionReference reference,
        HarnessExtensionManifest manifest,
        PluginLoadContext loadContext,
        IHarnessAgentPlugin plugin,
        string extractDirectory)
    {
        Reference = reference;
        Manifest = manifest;
        _loadContext = loadContext;
        _plugin = plugin;
        _extractDirectory = extractDirectory;
        LoadContextWeakRef = new WeakReference(loadContext, trackResurrection: true);
    }

    /// <summary>Verify package SHA-256 and file manifest, then load the unique <see cref="IHarnessAgentPlugin"/> in a collectible ALC.</summary>
    public static async Task<LoadedHarnessPlugin> LoadAsync(
        string packageDirectory,
        HarnessExtensionReference reference,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        ArgumentNullException.ThrowIfNull(reference);
        HarnessExtensionPackages.ValidateReference(reference);
        if (reference.Contract != HarnessExtensionContracts.AgentPlugin)
            throw new InvalidDataException($"Expected contract '{HarnessExtensionContracts.AgentPlugin}', got '{reference.Contract}'.");

        var (manifest, files) = await HarnessExtensionPackages.ReadAsync(packageDirectory, reference, ct).ConfigureAwait(false);
        var extractDir = Path.Combine(Path.GetTempPath(), "dougong-plugin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(extractDir);
        PluginLoadContext? alc = null;
        try
        {
            foreach (var entry in files)
                await File.WriteAllBytesAsync(Path.Combine(extractDir, entry.Key), entry.Value, ct).ConfigureAwait(false);

            alc = new PluginLoadContext(extractDir);
            var plugin = InstantiatePlugin(alc, Path.Combine(extractDir, manifest.EntryPoint));
            return new LoadedHarnessPlugin(reference, manifest, alc, plugin, extractDir);
        }
        catch
        {
            alc?.Unload();
            TryDelete(extractDir);
            throw;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IHarnessAgentPlugin InstantiatePlugin(PluginLoadContext alc, string entryAssemblyPath)
    {
        var assembly = alc.LoadFromAssemblyPath(entryAssemblyPath);
        Type[] types;
        try { types = assembly.GetExportedTypes(); }
        catch (ReflectionTypeLoadException ex) { types = ex.Types.OfType<Type>().ToArray(); }

        var candidates = types
            .Where(t => typeof(IHarnessAgentPlugin).IsAssignableFrom(t) && t is { IsAbstract: false, IsInterface: false })
            .ToArray();
        if (candidates.Length != 1)
            throw new InvalidDataException($"Expected exactly one public IHarnessAgentPlugin type in entry assembly, found {candidates.Length}.");

        return Activator.CreateInstance(candidates[0]) as IHarnessAgentPlugin
            ?? throw new InvalidDataException("Failed to instantiate IHarnessAgentPlugin.");
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        _plugin = null;
        var alc = _loadContext;
        _loadContext = null;
        alc?.Unload();
        TryDelete(_extractDirectory);
        return ValueTask.CompletedTask;
    }

    private static void TryDelete(string path)
    {
        try { if (Directory.Exists(path)) OwnedDirectory.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed class PluginLoadContext(string pluginDirectory) : AssemblyLoadContext(isCollectible: true)
    {
        private static readonly HashSet<string> SharedHostAssemblies = new(StringComparer.OrdinalIgnoreCase)
        {
            "Dougong.Agent",
            "Dougong.Evolution",
            "Microsoft.Extensions.AI.Abstractions"
        };

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name is null || SharedHostAssemblies.Contains(assemblyName.Name))
                return null;
            var candidate = Path.Combine(pluginDirectory, assemblyName.Name + ".dll");
            return File.Exists(candidate) ? LoadFromAssemblyPath(candidate) : null;
        }
    }
}

/// <summary>Result of evaluating host and plugin completion checks against a pinned bundle's completion policy.</summary>
public sealed record HarnessPluginCompletionOutcome(bool Accepted, IReadOnlyList<HarnessCheckResult> Checks);

/// <summary>Wires a verified <see cref="LoadedHarnessPlugin"/> into a <see cref="PinnedHarnessSession"/> runtime.</summary>
public static class HarnessPluginRuntime
{
    /// <summary>Creates an isolated, hash-verified <see cref="PinnedHarnessSession"/> for evaluating an unactivated trial bundle.</summary>
    public static PinnedHarnessSession CreateEvaluationSession(HarnessEvaluationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var frozen = HarnessBundleRules.Freeze(request.Bundle);
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(frozen, HarnessBundleRules.Json);
        if (frozen.Name != request.Version.Name || HarnessFiles.Hash(bytes) != request.Version.ContentHash || bytes.Length != request.Version.ByteLength)
            throw new InvalidDataException("Evaluation bundle does not match its declared version hash.");
        return new PinnedHarnessSession(new HarnessBundleBinding(request.TrialId, request.Version, 0), frozen);
    }

    /// <summary>
    /// Creates a <see cref="LoopAgentRuntime"/> combining host tools/interceptors/context with those contributed by
    /// the session's pinned <c>agent-plugin.v1</c> extension. Plugin tools cannot shadow host tool IDs and remain
    /// filtered by <see cref="HarnessToolPolicy.AllowedToolIds"/>.
    /// </summary>
    public static LoopAgentRuntime CreateRuntimeWithPlugin(
        this PinnedHarnessSession session,
        LoadedHarnessPlugin plugin,
        IChatClient client,
        IEnumerable<IAgentTool> hostTools,
        IToolApprover approver,
        IAgentStore? store = null,
        string? hostSystemPrompt = null,
        IReadOnlyList<IToolInterceptor>? hostInterceptors = null,
        Func<AgentRunRequest, CancellationToken, ValueTask<string?>>? hostUserContext = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(plugin);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(hostTools);
        ArgumentNullException.ThrowIfNull(approver);
        VerifyPinnedPlugin(session, plugin);

        var context = BuildContext(session, plugin);
        var hostToolList = hostTools.ToArray();
        var hostIds = hostToolList.Select(t => t.Descriptor.Id).ToHashSet(StringComparer.Ordinal);
        var pluginTools = plugin.Plugin.CreateTools(context) ?? [];
        var seenPluginIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tool in pluginTools)
        {
            if (tool is null) throw new InvalidDataException("Plugin returned a null tool.");
            if (hostIds.Contains(tool.Descriptor.Id))
                throw new InvalidDataException($"Plugin tool '{tool.Descriptor.Id}' cannot shadow a host tool.");
            if (!seenPluginIds.Add(tool.Descriptor.Id))
                throw new InvalidDataException($"Plugin registered duplicate tool '{tool.Descriptor.Id}'.");
        }

        var interceptors = new List<IToolInterceptor>();
        if (hostInterceptors is { Count: > 0 }) interceptors.AddRange(hostInterceptors);
        var pluginInterceptors = plugin.Plugin.CreateInterceptors(context) ?? [];
        foreach (var interceptor in pluginInterceptors)
            interceptors.Add(interceptor ?? throw new InvalidDataException("Plugin returned a null tool interceptor."));

        var pluginContextProvider = plugin.Plugin.CreateUserContextProvider(context);
        Func<AgentRunRequest, CancellationToken, ValueTask<string?>>? combinedContext = (hostUserContext, pluginContextProvider) switch
        {
            (null, null) => null,
            (not null, null) => hostUserContext,
            (null, not null) => pluginContextProvider,
            (not null, not null) => async (req, ct) =>
            {
                var a = await hostUserContext(req, ct).ConfigureAwait(false);
                var b = await pluginContextProvider(req, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(a)) return b;
                if (string.IsNullOrWhiteSpace(b)) return a;
                return a + "\n\n" + b;
            }
        };

        return session.CreateCore(
            client,
            hostToolList.Concat(pluginTools),
            approver,
            store,
            hostSystemPrompt,
            interceptors: interceptors,
            userContext: combinedContext);
    }

    /// <summary>
    /// Runs the pinned plugin's completion checks, ensures they cannot overwrite host checks, and validates
    /// the combined result against <see cref="PinnedHarnessSession.AcceptCompletion"/>.
    /// </summary>
    public static async Task<HarnessPluginCompletionOutcome> EvaluateCompletionWithPluginAsync(
        this PinnedHarnessSession session,
        LoadedHarnessPlugin plugin,
        AgentRunRequest request,
        AgentRunOutcome nativeOutcome,
        string nativeText,
        IReadOnlyList<HarnessCheckResult>? hostChecks = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(plugin);
        ArgumentNullException.ThrowIfNull(request);
        VerifyPinnedPlugin(session, plugin);

        var context = BuildContext(session, plugin);
        var hostList = hostChecks?.ToArray() ?? [];
        var hostNames = hostList.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var pluginChecks = await plugin.Plugin.EvaluateCompletionAsync(context, request, nativeOutcome, nativeText ?? "", ct)
            .ConfigureAwait(false) ?? [];
        foreach (var check in pluginChecks)
        {
            if (check is null) throw new InvalidDataException("Plugin returned a null completion check.");
            if (hostNames.Contains(check.Name))
                throw new InvalidDataException($"Plugin completion check '{check.Name}' cannot overwrite a host check.");
        }

        var combined = hostList.Concat(pluginChecks).ToArray();
        var accepted = session.AcceptCompletion(nativeOutcome, combined);
        return new HarnessPluginCompletionOutcome(accepted, Array.AsReadOnly(combined));
    }

    /// <summary>
    /// Creates a <see cref="LoopAgentRuntime"/> combining host tools/interceptors/context with those provided by
    /// an out-of-process <see cref="IsolatedHarnessPlugin"/> worker. Enforces identical non-shadowing and
    /// <see cref="HarnessToolPolicy.AllowedToolIds"/> rules as the in-process collectible path.
    /// </summary>
    public static LoopAgentRuntime CreateRuntimeWithIsolatedPlugin(
        this PinnedHarnessSession session,
        IsolatedHarnessPlugin plugin,
        IChatClient client,
        IEnumerable<IAgentTool> hostTools,
        IToolApprover approver,
        IAgentStore? store = null,
        string? hostSystemPrompt = null,
        IReadOnlyList<IToolInterceptor>? hostInterceptors = null,
        Func<AgentRunRequest, CancellationToken, ValueTask<string?>>? hostUserContext = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(plugin);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(hostTools);
        ArgumentNullException.ThrowIfNull(approver);
        if (session.ExecutionExtension is null || session.ExecutionExtension != plugin.Reference)
            throw new InvalidDataException("Isolated plugin does not match the session's pinned execution extension reference.");

        var hostToolList = hostTools.ToArray();
        var hostIds = hostToolList.Select(t => t.Descriptor.Id).ToHashSet(StringComparer.Ordinal);
        var pluginTools = plugin.CreateProxyTools();
        foreach (var tool in pluginTools)
        {
            if (hostIds.Contains(tool.Descriptor.Id))
                throw new InvalidDataException($"Plugin tool '{tool.Descriptor.Id}' cannot shadow a host tool.");
        }

        var interceptors = new List<IToolInterceptor>();
        if (hostInterceptors is { Count: > 0 }) interceptors.AddRange(hostInterceptors);
        interceptors.AddRange(plugin.CreateProxyInterceptors());

        var pluginContextProvider = plugin.CreateProxyUserContextProvider();
        Func<AgentRunRequest, CancellationToken, ValueTask<string?>>? combinedContext = (hostUserContext, pluginContextProvider) switch
        {
            (null, null) => null,
            (not null, null) => hostUserContext,
            (null, not null) => pluginContextProvider,
            (not null, not null) => async (req, ct) =>
            {
                var a = await hostUserContext(req, ct).ConfigureAwait(false);
                var b = await pluginContextProvider(req, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(a)) return b;
                if (string.IsNullOrWhiteSpace(b)) return a;
                return a + "\n\n" + b;
            }
        };

        return session.CreateCore(
            client,
            hostToolList.Concat(pluginTools),
            approver,
            store,
            hostSystemPrompt,
            interceptors: interceptors,
            userContext: combinedContext);
    }

    /// <summary>
    /// Runs the out-of-process isolated plugin's completion checks without allowing overwrites of host checks.
    /// </summary>
    public static async Task<HarnessPluginCompletionOutcome> EvaluateCompletionWithIsolatedPluginAsync(
        this PinnedHarnessSession session,
        IsolatedHarnessPlugin plugin,
        AgentRunRequest request,
        AgentRunOutcome nativeOutcome,
        string nativeText,
        IReadOnlyList<HarnessCheckResult>? hostChecks = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(plugin);
        ArgumentNullException.ThrowIfNull(request);
        if (session.ExecutionExtension is null || session.ExecutionExtension != plugin.Reference)
            throw new InvalidDataException("Isolated plugin does not match the session's pinned execution extension reference.");

        var hostList = hostChecks?.ToArray() ?? [];
        var hostNames = hostList.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var pluginChecks = await plugin.EvaluateCompletionAsync(request, nativeOutcome, nativeText ?? "", ct)
            .ConfigureAwait(false);
        foreach (var check in pluginChecks)
        {
            if (check is null) throw new InvalidDataException("Plugin returned a null completion check.");
            if (hostNames.Contains(check.Name))
                throw new InvalidDataException($"Plugin completion check '{check.Name}' cannot overwrite a host check.");
        }

        var combined = hostList.Concat(pluginChecks).ToArray();
        var accepted = session.AcceptCompletion(nativeOutcome, combined);
        return new HarnessPluginCompletionOutcome(accepted, Array.AsReadOnly(combined));
    }

    private static void VerifyPinnedPlugin(PinnedHarnessSession session, LoadedHarnessPlugin plugin)
    {
        if (session.ExecutionExtension is null || session.ExecutionExtension != plugin.Reference)
            throw new InvalidDataException("Loaded plugin does not match the session's pinned execution extension reference.");
    }

    private static HarnessPluginContext BuildContext(PinnedHarnessSession session, LoadedHarnessPlugin plugin) =>
        new(session.Binding.SessionId, session.Bundle.Name, session.Binding.Version.ContentHash, plugin.Reference.PackageHash);
}

/// <summary>
/// Connects M1 (<see cref="AgenticPatchCampaign"/>) to M2 (<see cref="ExecutableHarnessCampaign"/>):
/// uses a bounded <see cref="LoopAgentRuntime"/> inside an isolated clone to explore, edit, compile, and test
/// an executable extension before handing the verified diff back to the campaign.
/// </summary>
public sealed class AgenticExecutablePatchPlanner : IExecutableHarnessPatchPlanner
{
    private readonly IChatClient _client;
    private readonly SdkPatchValidationPlan _validationPlan;
    private readonly string _workRoot;
    private readonly Func<UsageDetails, HarnessResourceUsage> _meter;
    private readonly AgenticPatchOptions _options;

    public AgenticExecutablePatchPlanner(
        IChatClient client,
        SdkPatchValidationPlan validationPlan,
        string workRoot,
        Func<UsageDetails, HarnessResourceUsage> meter,
        AgenticPatchOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(validationPlan);
        ArgumentException.ThrowIfNullOrWhiteSpace(workRoot);
        ArgumentNullException.ThrowIfNull(meter);
        _client = client;
        _validationPlan = SdkPatchValidator.Freeze(validationPlan);
        _workRoot = Path.GetFullPath(workRoot);
        _meter = meter;
        _options = options ?? new();
    }

    public async Task<ExecutableHarnessPatchProposal> ProposeAsync(ExecutableHarnessPatchRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var failedTasks = request.Development.Observations
            .Where(o => !o.Passed)
            .Select(o => o.TaskId)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var sourceTaskIds = failedTasks.Length > 0
            ? failedTasks
            : request.Development.Observations.Select(o => o.TaskId).Distinct(StringComparer.Ordinal).Take(1).ToArray();

        var summary = BuildFailureSummary(request.Development);
        var failingChecks = _validationPlan.Checks.Where(c => c.BaselineExpectedExitCode != 0).Select(c => c.Name).ToArray();
        if (failingChecks.Length == 0)
            throw new InvalidOperationException("Validation plan must declare at least one failing baseline check for agentic repair.");

        var failures = failingChecks.ToDictionary(name => name, _ => summary, StringComparer.Ordinal);
        var validator = new SdkPatchValidator(Path.Combine(_workRoot, "agentic-round-" + Guid.NewGuid().ToString("N")));
        var campaign = new AgenticPatchCampaign(_client, validator, _meter);
        var result = await campaign.RunAsync(_validationPlan, failures, _options, delivery: null, ct: ct).ConfigureAwait(false);

        if (result.Validation?.Outcome == SdkPatchValidationOutcome.ReviewReady)
        {
            var patchPath = Path.Combine(result.Validation.Directory, "candidate.diff");
            var diff = await File.ReadAllTextAsync(patchPath, Encoding.UTF8, ct).ConfigureAwait(false);
            return new ExecutableHarnessPatchProposal(
                diff,
                result.Hypothesis ?? "Agentic extension repair",
                sourceTaskIds,
                result.Usage);
        }

        return new ExecutableHarnessPatchProposal("", result.Reason, sourceTaskIds, result.Usage);
    }

    private static string BuildFailureSummary(HarnessOptimizationRequest development)
    {
        var sb = new StringBuilder();
        sb.Append("Development failures (objective=").Append(development.Objective).AppendLine("):");
        foreach (var obs in development.Observations.Where(o => !o.Passed).Take(8))
        {
            var failedChecks = string.Join(", ", obs.Checks.Where(c => !c.Passed).Select(c => c.Name));
            sb.Append("- task=").Append(obs.TaskId).Append(" feedback=").Append(obs.Feedback);
            if (!string.IsNullOrEmpty(failedChecks)) sb.Append(" checks=[").Append(failedChecks).Append(']');
            sb.AppendLine();
            if (sb.Length > 6000) break;
        }
        var text = HarnessEvidenceRedaction.Redact(sb.ToString());
        return text.Length <= 8000 ? text : text[..8000];
    }
}

/// <summary>Explicit host approval payload presented before activating a validated candidate bundle.</summary>
public sealed record HarnessActivationProposal(
    string CampaignId,
    string BundleName,
    long ExpectedRevision,
    HarnessBundleVersion Candidate,
    HarnessExtensionReference? Extension,
    HarnessEvolutionResult Evaluation,
    HarnessDeliveryReceipt? Delivery);

/// <summary>Host decision returned by an interactive or policy-driven activation gate.</summary>
public sealed record HarnessActivationDecision(bool Approved, string Reason);

/// <summary>Result of a host-gated activation request.</summary>
public sealed record HarnessHostActivationResult(bool Activated, HarnessBundleActivation? Activation, string Reason);

/// <summary>
/// Host policy boundary for activating a validated bundle (with or without an executable plugin).
/// Never activates on rejection or missing reason, and uses compare-and-swap on the active revision.
/// </summary>
public sealed class HarnessHostActivationGate
{
    private readonly HarnessBundleStore _store;
    private readonly Func<HarnessActivationProposal, CancellationToken, Task<HarnessActivationDecision>> _confirm;

    public HarnessHostActivationGate(
        HarnessBundleStore store,
        Func<HarnessActivationProposal, CancellationToken, Task<HarnessActivationDecision>> confirm)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(confirm);
        _store = store;
        _confirm = confirm;
    }

    public async Task<HarnessHostActivationResult> RequestActivationAsync(
        string campaignId,
        HarnessBundleVersion candidate,
        HarnessEvolutionResult evaluation,
        HarnessDeliveryReceipt? delivery = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(campaignId);
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(evaluation);
        if (evaluation.Outcome is not (HarnessEvolutionOutcome.ValidatedCandidate or HarnessEvolutionOutcome.Promoted)
            || evaluation.Candidate != candidate)
            throw new InvalidDataException("Only an accepted candidate matching the evaluation result can request activation.");

        if (!Guid.TryParseExact(evaluation.RunId, "N", out _))
            throw new InvalidDataException("Activation requires a canonical 32-hex run ID backed by a recorded run journal.");
        if (evaluation.Original is null)
            throw new InvalidDataException("Evaluation result must record the evaluated baseline version.");

        System.Text.Json.JsonElement journal;
        try
        {
            journal = await _store.ReadRunJournalAsync(evaluation.RunId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new InvalidDataException("Recorded run journal not found for the evaluation run ID.", ex);
        }

        if (!journal.TryGetProperty("result", out var recordedEl)
            || System.Text.Json.JsonSerializer.Deserialize<HarnessEvolutionResult>(recordedEl, HarnessBundleRules.Json) != evaluation)
            throw new InvalidDataException("Evaluation result does not match the recorded run journal.");

        var bundle = await _store.ReadAsync(candidate, ct).ConfigureAwait(false);
        var current = await _store.GetActiveAsync(candidate.Name, ct).ConfigureAwait(false);
        if (current?.Version != evaluation.Original)
        {
            var evalHash = evaluation.Original.ContentHash[..Math.Min(12, evaluation.Original.ContentHash.Length)];
            var activeHash = current is null
                ? "none"
                : current.Version.ContentHash[..Math.Min(12, current.Version.ContentHash.Length)];
            return new HarnessHostActivationResult(false, current,
                $"Active baseline changed since evaluation (evaluated against {evalHash}, current active is {activeHash}); re-evaluate against the current active bundle.");
        }

        var expectedRevision = current?.Revision ?? 0;
        var extensionAsset = bundle.Assets.SingleOrDefault(a => a.Kind == HarnessAssetKind.ExecutionExtension);
        var extension = extensionAsset is null
            ? null
            : System.Text.Json.JsonSerializer.Deserialize<HarnessExtensionReference>(extensionAsset.Content, HarnessBundleRules.Json);

        var proposal = new HarnessActivationProposal(campaignId, candidate.Name, expectedRevision, candidate, extension, evaluation, delivery);
        var decision = await _confirm(proposal, ct).ConfigureAwait(false)
            ?? throw new InvalidDataException("Host activation gate returned null decision.");
        if (!decision.Approved || string.IsNullOrWhiteSpace(decision.Reason))
            return new HarnessHostActivationResult(false, current,
                string.IsNullOrWhiteSpace(decision.Reason) ? "Host rejected activation." : decision.Reason);

        var activated = await _store.ActivateAsync(candidate, expectedRevision, decision.Reason, ct).ConfigureAwait(false);
        return new HarnessHostActivationResult(true, activated, decision.Reason);
    }
}
