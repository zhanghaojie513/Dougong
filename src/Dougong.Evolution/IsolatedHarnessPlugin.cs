using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution;

/// <summary>Execution isolation strategy for <c>agent-plugin.v1</c> executable Harness extensions.</summary>
public enum HarnessPluginIsolationMode
{
    /// <summary>Runs inside the host process in a collectible AssemblyLoadContext.</summary>
    InProcessCollectible,

    /// <summary>Runs inside a dedicated child process with sanitized environment, per-call timeouts, and a working-set watchdog (process-level isolation, not an OS sandbox).</summary>
    OutOfProcessWorker
}

/// <summary>Thrown when an isolated plugin worker times out, exceeds resource limits, crashes, or returns invalid protocol data.</summary>
public sealed class HarnessPluginFaultException : Exception
{
    public string FaultKind { get; }

    public HarnessPluginFaultException(string faultKind, string message, Exception? inner = null)
        : base(message, inner)
    {
        FaultKind = faultKind;
    }
}

/// <summary>Resource limits and launch parameters for <see cref="IsolatedHarnessPlugin"/>.</summary>
public sealed record IsolatedPluginOptions
{
    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan CallTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan DescribeTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public long MaxWorkingSetBytes { get; init; } = 256L * 1024 * 1024;
    public int MaxResponseBytes { get; init; } = 512 * 1024;
    public string? WorkingDirectory { get; init; }
    public string? WorkerAssemblyPath { get; init; }
}

/// <summary>
/// Out-of-process stdio JSON-RPC host loop executed inside <c>Dougong.Evolution.PluginWorker</c>.
/// Loads a single hash-verified <c>agent-plugin.v1</c> package via <see cref="LoadedHarnessPlugin"/>
/// and serves tool, interceptor, context-provider, and completion-check RPC requests.
/// </summary>
public static class HarnessPluginWorkerHost
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<int> RunStdioAsync(CancellationToken ct = default)
    {
        Console.InputEncoding = new UTF8Encoding(false);
        Console.OutputEncoding = new UTF8Encoding(false);
        // Reserve the original stdout pipe exclusively for JSON-RPC framing so plugin
        // Console.WriteLine calls cannot corrupt or spoof protocol responses.
        var rpcOut = Console.Out;
        Console.SetOut(Console.Error);

        LoadedHarnessPlugin? loaded = null;
        HarnessPluginContext? pluginContext = null;
        Dictionary<string, IAgentTool> tools = new(StringComparer.Ordinal);
        Dictionary<string, IToolInterceptor> interceptors = new(StringComparer.Ordinal);
        Func<AgentRunRequest, CancellationToken, ValueTask<string?>>? userContextProvider = null;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var line = await Console.In.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;

                string id = "";
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    id = root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString()! : "";
                    var method = root.TryGetProperty("method", out var mEl) && mEl.ValueKind == JsonValueKind.String ? mEl.GetString()! : "";
                    var p = root.TryGetProperty("params", out var pEl) ? pEl : default;

                    switch (method)
                    {
                        case "plugin/init":
                        {
                            if (loaded is not null)
                                throw new InvalidOperationException("Plugin worker already initialized.");
                            var packagesRoot = p.GetProperty("packagesRoot").GetString()!;
                            var reference = p.GetProperty("reference").Deserialize<HarnessExtensionReference>(Json)
                                ?? throw new InvalidDataException("Missing extension reference.");
                            pluginContext = p.GetProperty("context").Deserialize<HarnessPluginContext>(Json)
                                ?? throw new InvalidDataException("Missing plugin context.");

                            loaded = await LoadedHarnessPlugin.LoadAsync(packagesRoot, reference, ct).ConfigureAwait(false);
                            var pluginTools = loaded.Plugin.CreateTools(pluginContext) ?? [];
                            foreach (var t in pluginTools)
                            {
                                if (t is null) throw new InvalidDataException("Plugin returned null tool.");
                                if (!tools.TryAdd(t.Descriptor.Id, t))
                                    throw new InvalidDataException($"Duplicate plugin tool '{t.Descriptor.Id}'.");
                            }

                            var pluginInterceptors = loaded.Plugin.CreateInterceptors(pluginContext) ?? [];
                            foreach (var ic in pluginInterceptors)
                            {
                                if (ic is null) throw new InvalidDataException("Plugin returned null interceptor.");
                                var key = ic.Name;
                                if (!interceptors.TryAdd(key, ic))
                                    interceptors[$"{key}#{interceptors.Count}"] = ic;
                            }

                            userContextProvider = loaded.Plugin.CreateUserContextProvider(pluginContext);
                            await WriteResponseAsync(rpcOut, id, new
                            {
                                pluginName = loaded.Plugin.Name,
                                manifest = loaded.Manifest,
                                tools = tools.Values.Select(t => new
                                {
                                    descriptor = t.Descriptor,
                                    defaultPermission = SafeDefaultPermission(t),
                                    defaultExecution = SafeDefaultExecution(t)
                                }).ToArray(),
                                interceptors = interceptors.Keys.ToArray(),
                                hasUserContextProvider = userContextProvider is not null
                            }, null).ConfigureAwait(false);
                            break;
                        }

                        case "tool/describe":
                        {
                            EnsureInit(loaded);
                            var toolId = p.GetProperty("toolId").GetString()!;
                            if (!tools.TryGetValue(toolId, out var tool))
                                throw new InvalidOperationException($"Unknown plugin tool '{toolId}'.");
                            var args = p.TryGetProperty("arguments", out var argsEl) ? argsEl : default;
                            ToolPermission permission;
                            try { permission = tool.DescribePermission(args) ?? ToolPermission.Unknown; }
                            catch { permission = ToolPermission.Unknown; }
                            ToolExecutionPlan execution;
                            try { execution = tool.DescribeExecution(args) ?? ToolExecutionPlan.Serial; }
                            catch { execution = ToolExecutionPlan.Serial; }
                            IReadOnlyList<string> fileDependencies;
                            try { fileDependencies = tool.DescribeFileDependencies(args) ?? []; }
                            catch { fileDependencies = []; }
                            await WriteResponseAsync(rpcOut, id, new
                            {
                                permission,
                                execution,
                                fileDependencies
                            }, null).ConfigureAwait(false);
                            break;
                        }

                        case "tool/execute":
                        {
                            EnsureInit(loaded);
                            var invocation = p.Deserialize<ToolInvocation>(Json)
                                ?? throw new InvalidDataException("Missing ToolInvocation.");
                            if (!tools.TryGetValue(invocation.ToolId, out var tool))
                                throw new InvalidOperationException($"Unknown plugin tool '{invocation.ToolId}'.");
                            var result = await tool.ExecuteAsync(invocation, ct).ConfigureAwait(false);
                            await WriteResponseAsync(rpcOut, id, new
                            {
                                content = result.Content,
                                details = result.Details
                            }, null).ConfigureAwait(false);
                            break;
                        }

                        case "interceptor/intercept":
                        {
                            EnsureInit(loaded);
                            var name = p.GetProperty("name").GetString()!;
                            if (!interceptors.TryGetValue(name, out var ic))
                                throw new InvalidOperationException($"Unknown interceptor '{name}'.");
                            var ctx = p.GetProperty("context").Deserialize<ToolInterceptionContext>(Json)
                                ?? throw new InvalidDataException("Missing ToolInterceptionContext.");
                            var res = await ic.InterceptAsync(ctx, ct).ConfigureAwait(false);
                            await WriteResponseAsync(rpcOut, id, res, null).ConfigureAwait(false);
                            break;
                        }

                        case "context/build":
                        {
                            EnsureInit(loaded);
                            if (userContextProvider is null)
                            {
                                await WriteResponseAsync(rpcOut, id, new { text = (string?)null }, null).ConfigureAwait(false);
                                break;
                            }
                            var req = p.Deserialize<WorkerRunRequestDto>(Json)
                                ?? throw new InvalidDataException("Missing request.");
                            var agentReq = new AgentRunRequest(req.SessionId, req.TurnId, [], req.UserInput, req.MaxToolRounds);
                            var text = await userContextProvider(agentReq, ct).ConfigureAwait(false);
                            await WriteResponseAsync(rpcOut, id, new { text }, null).ConfigureAwait(false);
                            break;
                        }

                        case "completion/evaluate":
                        {
                            EnsureInit(loaded);
                            var req = p.GetProperty("request").Deserialize<WorkerRunRequestDto>(Json)
                                ?? throw new InvalidDataException("Missing request.");
                            var outcome = Enum.Parse<AgentRunOutcome>(p.GetProperty("nativeOutcome").GetString()!);
                            var nativeText = p.GetProperty("nativeText").GetString() ?? "";
                            var agentReq = new AgentRunRequest(req.SessionId, req.TurnId, [], req.UserInput, req.MaxToolRounds);
                            var checks = await loaded!.Plugin.EvaluateCompletionAsync(pluginContext!, agentReq, outcome, nativeText, ct)
                                .ConfigureAwait(false) ?? [];
                            await WriteResponseAsync(rpcOut, id, new { checks }, null).ConfigureAwait(false);
                            break;
                        }

                        case "plugin/shutdown":
                        {
                            await WriteResponseAsync(rpcOut, id, new { ok = true }, null).ConfigureAwait(false);
                            return 0;
                        }

                        default:
                            await WriteResponseAsync(rpcOut, id, null, $"Unknown method '{method}'.").ConfigureAwait(false);
                            break;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    await WriteResponseAsync(rpcOut, id, null, $"{ex.GetType().Name}: {ex.Message}").ConfigureAwait(false);
                }
            }
            return 0;
        }
        finally
        {
            if (loaded is not null)
                await loaded.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static void EnsureInit(LoadedHarnessPlugin? loaded)
    {
        if (loaded is null)
            throw new InvalidOperationException("Plugin worker has not been initialized.");
    }

    private static ToolPermission SafeDefaultPermission(IAgentTool tool)
    {
        try
        {
            using var empty = JsonDocument.Parse("{}");
            return tool.DescribePermission(empty.RootElement);
        }
        catch
        {
            return ToolPermission.Unknown;
        }
    }

    private static ToolExecutionPlan SafeDefaultExecution(IAgentTool tool)
    {
        try
        {
            using var empty = JsonDocument.Parse("{}");
            return tool.DescribeExecution(empty.RootElement);
        }
        catch
        {
            return ToolExecutionPlan.Serial;
        }
    }

    private static async Task WriteResponseAsync(TextWriter rpcOut, string id, object? result, string? error)
    {
        var payload = JsonSerializer.Serialize(new { id, result, error }, Json);
        await rpcOut.WriteLineAsync(payload).ConfigureAwait(false);
        await rpcOut.FlushAsync().ConfigureAwait(false);
    }

    internal sealed record WorkerRunRequestDto(string SessionId, string TurnId, string UserInput, int MaxToolRounds);
}

/// <summary>
/// Out-of-process execution proxy for a verified <c>agent-plugin.v1</c> extension.
/// Provides process-level isolation (environment secret stripping, hard per-call timeouts,
/// in-flight working-set memory watchdog, response byte caps, and clean process-tree teardown);
/// this is process isolation, not an OS security sandbox.
/// </summary>
public sealed class IsolatedHarnessPlugin : IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> AllowedWorkerEnvKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "PATH", "PATHEXT", "SYSTEMROOT", "WINDIR", "COMSPEC",
        "DOTNET_ROOT", "DOTNET_ROOT(x86)", "DOTNET_HOST_PATH", "DOTNET_MULTILEVEL_LOOKUP",
        "LANG", "TZ", "TERM", "PROCESSOR_ARCHITECTURE", "NUMBER_OF_PROCESSORS"
    };

    private readonly Process _process;
    private readonly IsolatedPluginOptions _options;
    private readonly string _sandboxHome;
    private readonly SemaphoreSlim _rpcGate = new(1, 1);
    private IReadOnlyList<WorkerToolMeta> _toolMetas;
    private IReadOnlyList<string> _interceptorNames;
    private bool _hasUserContextProvider;
    private int _nextId;
    private bool _disposed;

    public HarnessExtensionReference Reference { get; }
    public HarnessExtensionManifest Manifest { get; private set; }
    public string PluginName { get; private set; }
    public HarnessPluginContext Context { get; }
    public int? WorkerProcessId => _disposed ? null : SafePid();

    private IsolatedHarnessPlugin(
        Process process,
        IsolatedPluginOptions options,
        string sandboxHome,
        HarnessExtensionReference reference,
        HarnessExtensionManifest manifest,
        string pluginName,
        HarnessPluginContext context,
        IReadOnlyList<WorkerToolMeta> toolMetas,
        IReadOnlyList<string> interceptorNames,
        bool hasUserContextProvider)
    {
        _process = process;
        _options = options;
        _sandboxHome = sandboxHome;
        Reference = reference;
        Manifest = manifest;
        PluginName = pluginName;
        Context = context;
        _toolMetas = toolMetas;
        _interceptorNames = interceptorNames;
        _hasUserContextProvider = hasUserContextProvider;
    }

    public static async Task<IsolatedHarnessPlugin> StartAsync(
        string packagesRoot,
        HarnessExtensionReference reference,
        HarnessPluginContext context,
        IsolatedPluginOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagesRoot);
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(context);
        if (reference.Contract != HarnessExtensionContracts.AgentPlugin)
            throw new InvalidDataException($"Expected '{HarnessExtensionContracts.AgentPlugin}' contract, got '{reference.Contract}'.");

        options ??= new IsolatedPluginOptions();
        ValidateOptions(options);

        // Verify package integrity in the host before spawning any child process.
        await HarnessExtensionPackages.VerifyAsync(packagesRoot, reference, ct).ConfigureAwait(false);

        var workerDll = ResolveWorkerAssemblyPath(options);
        var evolutionDll = ResolveEvolutionAssemblyPath(workerDll);

        var sandboxHome = Path.Combine(Path.GetTempPath(), "dougong-plugin-worker-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sandboxHome);
        var workDir = string.IsNullOrWhiteSpace(options.WorkingDirectory) ? sandboxHome : Path.GetFullPath(options.WorkingDirectory);

        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workDir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("exec");
        psi.ArgumentList.Add(workerDll);
        psi.ArgumentList.Add("--evolution-dll");
        psi.ArgumentList.Add(evolutionDll);

        SanitizeEnvironment(psi, sandboxHome);

        Process? process = null;
        try
        {
            process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start Dougong.Evolution.PluginWorker.");
            // Drain stderr asynchronously with a bounded cap so worker logs never deadlock pipe buffers.
            _ = DrainBoundedStderrAsync(process.StandardError);

            var instance = new IsolatedHarnessPlugin(
                process, options, sandboxHome, reference,
                new HarnessExtensionManifest(reference.Contract, "", []),
                "", context, [], [], false);

            var initResult = await instance.InvokeRpcAsync(
                "plugin/init",
                new { packagesRoot = Path.GetFullPath(packagesRoot), reference, context },
                options.StartupTimeout,
                ct).ConfigureAwait(false);

            instance.PluginName = initResult.GetProperty("pluginName").GetString()
                ?? throw new InvalidDataException("Worker init missing pluginName.");
            instance.Manifest = initResult.GetProperty("manifest").Deserialize<HarnessExtensionManifest>(Json)
                ?? throw new InvalidDataException("Worker init missing manifest.");
            instance._toolMetas = Array.AsReadOnly(initResult.GetProperty("tools").Deserialize<WorkerToolMeta[]>(Json) ?? []);
            instance._interceptorNames = Array.AsReadOnly(initResult.GetProperty("interceptors").Deserialize<string[]>(Json) ?? []);
            instance._hasUserContextProvider = initResult.TryGetProperty("hasUserContextProvider", out var hc) && hc.GetBoolean();

            return instance;
        }
        catch
        {
            KillProcessTree(process);
            process?.Dispose();
            TryDeleteDirectory(sandboxHome);
            throw;
        }
    }

    public IReadOnlyList<IAgentTool> CreateProxyTools() =>
        Array.AsReadOnly(_toolMetas.Select(m => (IAgentTool)new WorkerProxyTool(this, m)).ToArray());

    public IReadOnlyList<IToolInterceptor> CreateProxyInterceptors() =>
        Array.AsReadOnly(_interceptorNames.Select(n => (IToolInterceptor)new WorkerProxyInterceptor(this, n)).ToArray());

    public Func<AgentRunRequest, CancellationToken, ValueTask<string?>>? CreateProxyUserContextProvider()
    {
        if (!_hasUserContextProvider) return null;
        return async (request, ct) =>
        {
            var res = await InvokeRpcAsync(
                "context/build",
                new HarnessPluginWorkerHost.WorkerRunRequestDto(request.SessionId, request.TurnId, request.UserInput, request.MaxToolRounds),
                _options.CallTimeout,
                ct).ConfigureAwait(false);
            return res.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        };
    }

    public async Task<IReadOnlyList<HarnessCheckResult>> EvaluateCompletionAsync(
        AgentRunRequest request,
        AgentRunOutcome nativeOutcome,
        string nativeText,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var res = await InvokeRpcAsync(
            "completion/evaluate",
            new
            {
                request = new HarnessPluginWorkerHost.WorkerRunRequestDto(request.SessionId, request.TurnId, request.UserInput, request.MaxToolRounds),
                nativeOutcome = nativeOutcome.ToString(),
                nativeText = nativeText ?? ""
            },
            _options.CallTimeout,
            ct).ConfigureAwait(false);
        var checks = res.GetProperty("checks").Deserialize<HarnessCheckResult[]>(Json) ?? [];
        return Array.AsReadOnly(checks);
    }

    internal async Task<JsonElement> InvokeRpcAsync(string method, object? parameters, TimeSpan timeout, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _rpcGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_process.HasExited)
                throw new HarnessPluginFaultException("WorkerCrashed", $"Isolated plugin worker exited prematurely (exit code {_process.ExitCode}).");

            CheckMemoryLimit();

            var id = Interlocked.Increment(ref _nextId).ToString();
            var payload = JsonSerializer.Serialize(new { id, method, @params = parameters }, Json);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);
            using var memoryCts = new CancellationTokenSource();
            using var rpcCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, memoryCts.Token);
            using var watchdogStopCts = new CancellationTokenSource();
            long breachedWorkingSet = 0;

            var watchdog = WatchMemoryLimitAsync(watchdogStopCts.Token, actual =>
            {
                Interlocked.CompareExchange(ref breachedWorkingSet, actual, 0);
                KillProcessTree(_process);
                try { memoryCts.Cancel(); } catch { }
            });

            try
            {
                await _process.StandardInput.WriteLineAsync(payload.AsMemory(), rpcCts.Token).ConfigureAwait(false);
                await _process.StandardInput.FlushAsync(rpcCts.Token).ConfigureAwait(false);

                var responseLine = await ReadBoundedLineAsync(_process.StandardOutput, _options.MaxResponseBytes, rpcCts.Token)
                    .ConfigureAwait(false);
                var breachedAfterRead = Volatile.Read(ref breachedWorkingSet);
                if (breachedAfterRead > 0)
                    throw CreateMemoryLimitFault(breachedAfterRead);
                if (responseLine is null)
                {
                    KillProcessTree(_process);
                    throw new HarnessPluginFaultException("WorkerCrashed", $"Isolated plugin worker closed stdout during '{method}'.");
                }

                CheckMemoryLimit();

                using var doc = JsonDocument.Parse(responseLine);
                var root = doc.RootElement;
                if (!root.TryGetProperty("id", out var respId) || respId.ValueKind != JsonValueKind.String || respId.GetString() != id)
                {
                    KillProcessTree(_process);
                    throw new HarnessPluginFaultException("ProtocolError", $"Worker response id mismatch for '{method}' (expected '{id}').");
                }
                if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(err.GetString()))
                    throw new HarnessPluginFaultException("PluginError", err.GetString()!);
                if (!root.TryGetProperty("result", out var result))
                    throw new HarnessPluginFaultException("ProtocolError", $"Worker response for '{method}' omitted result.");
                return result.Clone();
            }
            catch (OperationCanceledException) when (Volatile.Read(ref breachedWorkingSet) is > 0 and var breached)
            {
                throw CreateMemoryLimitFault(breached);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeoutCts.IsCancellationRequested)
            {
                KillProcessTree(_process);
                throw new HarnessPluginFaultException("Timeout", $"Isolated plugin worker timed out after {timeout.TotalSeconds:F1}s during '{method}' and was terminated.");
            }
            catch (HarnessPluginFaultException ex)
            {
                var breached = Volatile.Read(ref breachedWorkingSet);
                if (breached > 0 && ex.FaultKind != "MemoryLimitExceeded")
                    throw CreateMemoryLimitFault(breached);
                if (ex.FaultKind is "ResponseTooLarge" or "ProtocolError" or "WorkerCrashed" or "MemoryLimitExceeded")
                    KillProcessTree(_process);
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var breached = Volatile.Read(ref breachedWorkingSet);
                if (breached > 0)
                    throw CreateMemoryLimitFault(breached);
                KillProcessTree(_process);
                throw new HarnessPluginFaultException("ProtocolError", $"Isolated plugin worker communication failed during '{method}': {ex.Message}", ex);
            }
            finally
            {
                try { watchdogStopCts.Cancel(); } catch { }
                try { await watchdog.ConfigureAwait(false); } catch { }
            }
        }
        finally
        {
            _rpcGate.Release();
        }
    }

    private HarnessPluginFaultException CreateMemoryLimitFault(long actual) =>
        new("MemoryLimitExceeded",
            $"Isolated plugin worker working set ({actual} B) exceeded limit ({_options.MaxWorkingSetBytes} B) and was terminated.");

    private async Task WatchMemoryLimitAsync(CancellationToken ct, Action<long> onBreach)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(50, ct).ConfigureAwait(false);
                if (TryGetExceededWorkingSet(out var actual))
                {
                    onBreach(actual);
                    return;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException) { }
    }

    private bool TryGetExceededWorkingSet(out long actual)
    {
        actual = 0;
        try
        {
            _process.Refresh();
            if (!_process.HasExited)
            {
                var workingSet = _process.WorkingSet64;
                if (workingSet > _options.MaxWorkingSetBytes)
                {
                    actual = workingSet;
                    return true;
                }
            }
        }
        catch (InvalidOperationException) { }
        return false;
    }

    private void CheckMemoryLimit()
    {
        if (TryGetExceededWorkingSet(out var actual))
        {
            KillProcessTree(_process);
            throw CreateMemoryLimitFault(actual);
        }
    }

    private JsonElement DescribeToolSync(string toolId, JsonElement arguments)
    {
        JsonElement safeArgs;
        if (arguments.ValueKind == JsonValueKind.Undefined)
        {
            using var empty = JsonDocument.Parse("{}");
            safeArgs = empty.RootElement.Clone();
        }
        else
        {
            safeArgs = arguments.Clone();
        }

        // Offload onto the ThreadPool so synchronous callers running under a SynchronizationContext
        // (e.g. desktop UI threads) cannot deadlock while waiting on the async RPC gate.
        var describeTimeout = _options.DescribeTimeout <= _options.CallTimeout ? _options.DescribeTimeout : _options.CallTimeout;
        return Task.Run(() => InvokeRpcAsync(
            "tool/describe",
            new { toolId, arguments = safeArgs },
            describeTimeout,
            CancellationToken.None)).GetAwaiter().GetResult();
    }

    private static async Task<string?> ReadBoundedLineAsync(StreamReader reader, int maxBytes, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buffer = new char[1];
        var utf8Bytes = 0;
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(0, 1), ct).ConfigureAwait(false);
            if (read == 0)
                return sb.Length == 0 ? null : sb.ToString();
            var ch = buffer[0];
            if (ch == '\n')
                return sb.ToString().TrimEnd('\r');
            utf8Bytes += ch <= 0x7F ? 1 : ch <= 0x7FF ? 2 : char.IsSurrogate(ch) ? 2 : 3;
            if (utf8Bytes > maxBytes)
                throw new HarnessPluginFaultException("ResponseTooLarge", $"Isolated plugin worker exceeded max response size ({maxBytes} bytes).");
            sb.Append(ch);
        }
    }

    private static async Task DrainBoundedStderrAsync(StreamReader stderr)
    {
        try
        {
            var buf = new char[1024];
            while (await stderr.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false) > 0) { }
        }
        catch { }
    }

    internal static void SanitizeWorkerEnvironment(ProcessStartInfo psi, string sandboxHome)
    {
        // Strict allowlist: drops all host credentials, proxy secrets, SSH_AUTH_SOCK,
        // DOTNET_STARTUP_HOOKS, CORECLR_PROFILER*, LD_PRELOAD, DYLD_INSERT_LIBRARIES, etc.
        var kept = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in psi.Environment)
        {
            if (kv.Value is null) continue;
            if (AllowedWorkerEnvKeys.Contains(kv.Key) || kv.Key.StartsWith("LC_", StringComparison.OrdinalIgnoreCase))
                kept[kv.Key] = kv.Value;
        }
        psi.Environment.Clear();
        foreach (var kv in kept)
            psi.Environment[kv.Key] = kv.Value;

        psi.Environment["HOME"] = sandboxHome;
        psi.Environment["USERPROFILE"] = sandboxHome;
        psi.Environment["TMPDIR"] = sandboxHome;
        psi.Environment["TEMP"] = sandboxHome;
        psi.Environment["TMP"] = sandboxHome;
        psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        psi.Environment["DOTNET_NOLOGO"] = "1";
    }

    private static void SanitizeEnvironment(ProcessStartInfo psi, string sandboxHome) =>
        SanitizeWorkerEnvironment(psi, sandboxHome);

    private static string ResolveWorkerAssemblyPath(IsolatedPluginOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.WorkerAssemblyPath))
        {
            var full = Path.GetFullPath(options.WorkerAssemblyPath);
            if (!File.Exists(full))
                throw new FileNotFoundException("Configured Dougong.Evolution.PluginWorker.dll not found.", full);
            return full;
        }

        var asmLocation = typeof(IsolatedHarnessPlugin).Assembly.Location;
        var asmDir = string.IsNullOrWhiteSpace(asmLocation) ? null : Path.GetDirectoryName(asmLocation);
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "dougong-plugin-worker", "Dougong.Evolution.PluginWorker.dll")
        };
        if (!string.IsNullOrWhiteSpace(asmDir))
            candidates.Add(Path.Combine(asmDir, "dougong-plugin-worker", "Dougong.Evolution.PluginWorker.dll"));

        foreach (var path in candidates)
            if (File.Exists(path)) return Path.GetFullPath(path);

        throw new FileNotFoundException(
            "Could not locate dougong-plugin-worker/Dougong.Evolution.PluginWorker.dll. Ensure Dougong.Evolution worker assets are copied to the output directory or set IsolatedPluginOptions.WorkerAssemblyPath.");
    }

    internal static string ResolveEvolutionAssemblyPath(
        string workerDll,
        string? assemblyLocationOverride = null,
        string? baseDirectoryOverride = null)
    {
        var asmLocation = assemblyLocationOverride ?? typeof(IsolatedHarnessPlugin).Assembly.Location;
        var baseDir = baseDirectoryOverride ?? AppContext.BaseDirectory;
        var workerDir = string.IsNullOrWhiteSpace(workerDll) ? null : Path.GetDirectoryName(Path.GetFullPath(workerDll));

        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(asmLocation))
            candidates.Add(asmLocation);
        if (!string.IsNullOrWhiteSpace(baseDir))
            candidates.Add(Path.Combine(baseDir, "Dougong.Evolution.dll"));
        if (!string.IsNullOrWhiteSpace(workerDir))
        {
            candidates.Add(Path.Combine(workerDir, "Dougong.Evolution.dll"));
            candidates.Add(Path.GetFullPath(Path.Combine(workerDir, "..", "Dougong.Evolution.dll")));
        }

        foreach (var candidate in candidates.Distinct(StringComparer.Ordinal))
        {
            if (File.Exists(candidate))
                return Path.GetFullPath(candidate);
        }

        throw new InvalidOperationException(
            $"Cannot locate Dougong.Evolution.dll for out-of-process plugin worker. Searched: {string.Join(", ", candidates)}. " +
            "Single-file hosts have an empty Assembly.Location and must place Dougong.Evolution.dll in AppContext.BaseDirectory or alongside the worker assembly.");
    }

    private static void ValidateOptions(IsolatedPluginOptions options)
    {
        if (options.StartupTimeout <= TimeSpan.Zero || options.CallTimeout <= TimeSpan.Zero
            || options.DescribeTimeout <= TimeSpan.Zero
            || options.MaxWorkingSetBytes < 16L * 1024 * 1024 || options.MaxResponseBytes < 4096)
            throw new ArgumentException("Invalid isolated plugin options.", nameof(options));
    }

    private bool IsWorkerExited()
    {
        try { return _process.HasExited; } catch { return true; }
    }

    private int? SafePid()
    {
        try { return _process.HasExited ? null : _process.Id; } catch { return null; }
    }

    private static void KillProcessTree(Process? process)
    {
        if (process is null) return;
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) OwnedDirectory.Delete(path); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (!_process.HasExited)
            {
                await _rpcGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    var shutdown = JsonSerializer.Serialize(new { id = "shutdown", method = "plugin/shutdown" }, Json);
                    await _process.StandardInput.WriteLineAsync(shutdown).ConfigureAwait(false);
                    await _process.StandardInput.FlushAsync().ConfigureAwait(false);
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await _process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                }
                catch { }
                finally { _rpcGate.Release(); }
            }
        }
        catch { }
        finally
        {
            KillProcessTree(_process);
            _process.Dispose();
            _rpcGate.Dispose();
            TryDeleteDirectory(_sandboxHome);
        }
    }

    private sealed record WorkerToolMeta(ToolDescriptor Descriptor);

    private sealed class WorkerProxyTool(IsolatedHarnessPlugin owner, WorkerToolMeta meta) : IAgentTool
    {
        private readonly object _describeCacheLock = new();
        private string? _lastDescribeArgs;
        private long _lastDescribeTimestamp;
        private JsonElement _lastDescribePayload;

        public ToolDescriptor Descriptor => meta.Descriptor;

        private JsonElement DescribeCachedOrLive(JsonElement arguments)
        {
            var raw = arguments.ValueKind == JsonValueKind.Undefined ? "{}" : arguments.GetRawText();
            var now = Stopwatch.GetTimestamp();
            if (!owner._disposed && !owner.IsWorkerExited())
            {
                lock (_describeCacheLock)
                {
                    if (_lastDescribeArgs == raw
                        && _lastDescribePayload.ValueKind == JsonValueKind.Object
                        && Stopwatch.GetElapsedTime(_lastDescribeTimestamp, now) < TimeSpan.FromSeconds(2))
                    {
                        return _lastDescribePayload;
                    }
                }
            }

            try
            {
                var res = owner.DescribeToolSync(meta.Descriptor.Id, arguments);
                lock (_describeCacheLock)
                {
                    _lastDescribeArgs = raw;
                    _lastDescribeTimestamp = Stopwatch.GetTimestamp();
                    _lastDescribePayload = res;
                }
                return res;
            }
            catch
            {
                lock (_describeCacheLock)
                {
                    _lastDescribeArgs = null;
                    _lastDescribePayload = default;
                }
                throw;
            }
        }

        public ToolPermission DescribePermission(JsonElement arguments)
        {
            try
            {
                var res = DescribeCachedOrLive(arguments);
                if (res.TryGetProperty("permission", out var permEl) && permEl.ValueKind == JsonValueKind.Object)
                {
                    var perm = permEl.Deserialize<ToolPermission>(Json);
                    if (perm is not null)
                        return perm with
                        {
                            Paths = perm.Paths ?? [],
                            Commands = perm.Commands ?? [],
                            Domains = perm.Domains ?? []
                        };
                }
                return ToolPermission.Unknown;
            }
            catch
            {
                // Fail closed: never fall back to cached init-time ToolAccess.None.
                return ToolPermission.Unknown;
            }
        }

        public ToolExecutionPlan DescribeExecution(JsonElement arguments)
        {
            try
            {
                var res = DescribeCachedOrLive(arguments);
                if (res.TryGetProperty("execution", out var execEl) && execEl.ValueKind == JsonValueKind.Object)
                {
                    var exec = execEl.Deserialize<ToolExecutionPlan>(Json);
                    if (exec is not null)
                        return exec with
                        {
                            Reads = exec.Reads ?? [],
                            Writes = exec.Writes ?? []
                        };
                }
                return ToolExecutionPlan.Serial;
            }
            catch
            {
                return ToolExecutionPlan.Serial;
            }
        }

        public IReadOnlyList<string> DescribeFileDependencies(JsonElement arguments)
        {
            try
            {
                var res = DescribeCachedOrLive(arguments);
                if (res.TryGetProperty("fileDependencies", out var depsEl) && depsEl.ValueKind == JsonValueKind.Array)
                {
                    var deps = depsEl.Deserialize<string[]>(Json);
                    if (deps is not null)
                        return Array.AsReadOnly(deps);
                }
                return [];
            }
            catch
            {
                return [];
            }
        }

        public async ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
        {
            var res = await owner.InvokeRpcAsync("tool/execute", invocation, owner._options.CallTimeout, cancellationToken)
                .ConfigureAwait(false);
            var content = res.GetProperty("content").Clone();
            JsonElement? details = res.TryGetProperty("details", out var d) && d.ValueKind != JsonValueKind.Null ? d.Clone() : null;
            return new AgentToolResult(content, details);
        }
    }

    private sealed class WorkerProxyInterceptor(IsolatedHarnessPlugin owner, string name) : IToolInterceptor
    {
        public string Name => name;

        public async ValueTask<InterceptionResult> InterceptAsync(ToolInterceptionContext context, CancellationToken cancellationToken = default)
        {
            try
            {
                var res = await owner.InvokeRpcAsync(
                    "interceptor/intercept",
                    new { name, context },
                    owner._options.CallTimeout,
                    cancellationToken).ConfigureAwait(false);
                return res.Deserialize<InterceptionResult>(Json)
                    ?? InterceptionResult.Deny($"Isolated plugin interceptor '{name}' returned null decision.");
            }
            catch (HarnessPluginFaultException ex)
            {
                return InterceptionResult.Deny($"Isolated plugin interceptor '{name}' faulted ({ex.FaultKind}): {ex.Message}");
            }
        }
    }
}
