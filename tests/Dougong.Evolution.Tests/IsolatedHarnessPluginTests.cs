using System.Diagnostics;
using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution.Tests;

public sealed class IsolatedHarnessPluginTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dougong-e2-tests-" + Guid.NewGuid().ToString("N"));

    public IsolatedHarnessPluginTests() => Directory.CreateDirectory(_root);

    public void Dispose() => OwnedTestDirectory.Delete(_root);

    [Fact]
    public async Task IsolatedHarnessPlugin_ExecutesOutOfProcess_StripsSecrets_AndSupportsFullPluginSurface()
    {
        var (packagesRoot, extRef) = await BuildTestPluginPackageAsync();
        // Only set benign test-only environment variables process-wide; never mutate runtime-critical
        // variables like DOTNET_STARTUP_HOOKS or HTTPS_PROXY that would poison parallel dotnet tests.
        var prevProviderKey = Environment.GetEnvironmentVariable("DOUGONG_PROVIDER_KEY");
        var prevSecret = Environment.GetEnvironmentVariable("MY_SECRET_TOKEN");
        var prevUnlisted = Environment.GetEnvironmentVariable("DOUGONG_UNLISTED_NON_SECRET");
        Environment.SetEnvironmentVariable("DOUGONG_PROVIDER_KEY", "sk-host-secret-never-leak");
        Environment.SetEnvironmentVariable("MY_SECRET_TOKEN", "tok-host-secret-never-leak");
        Environment.SetEnvironmentVariable("DOUGONG_UNLISTED_NON_SECRET", "allowlist-must-strip-me");
        try
        {
            var context = new HarnessPluginContext("sess-e2", "test-bundle", "bundle-hash", extRef.PackageHash);
            await using var isolated = await IsolatedHarnessPlugin.StartAsync(
                packagesRoot, extRef, context,
                new IsolatedPluginOptions { CallTimeout = TimeSpan.FromSeconds(10) });

            Assert.Equal("E2ProbePlugin", isolated.PluginName);
            Assert.NotNull(isolated.WorkerProcessId);
            Assert.NotEqual(Environment.ProcessId, isolated.WorkerProcessId);

            // 1. Proxy tool executes in child process, ignores plugin Console.WriteLine noise, and cannot see stripped host secrets/unlisted vars.
            var tools = isolated.CreateProxyTools();
            var echoTool = Assert.Single(tools, t => t.Descriptor.Id == "isolated_echo");
            var args = JsonDocument.Parse("""{"msg":"hello-e2"}""").RootElement.Clone();
            var result = await echoTool.ExecuteAsync(new ToolInvocation("inv-1", "isolated_echo", args), CancellationToken.None);
            Assert.Equal("hello-e2", result.Content.GetProperty("msg").GetString());
            Assert.NotEqual(Environment.ProcessId, result.Content.GetProperty("pid").GetInt32());
            Assert.Equal(isolated.WorkerProcessId, result.Content.GetProperty("pid").GetInt32());
            Assert.Equal(JsonValueKind.Null, result.Content.GetProperty("providerKey").ValueKind);
            Assert.Equal(JsonValueKind.Null, result.Content.GetProperty("secretToken").ValueKind);
            Assert.Equal(JsonValueKind.Null, result.Content.GetProperty("unlistedVar").ValueKind);

            // 2. Proxy interceptor runs out-of-process.
            var interceptor = Assert.Single(isolated.CreateProxyInterceptors());
            var denyCtx = new ToolInterceptionContext("sess-e2", "t1", "inv-2", "isolated_echo",
                JsonDocument.Parse("""{"block":true}""").RootElement.Clone(), ToolPermission.Unknown, _root);
            var deny = await interceptor.InterceptAsync(denyCtx);
            Assert.Equal(InterceptionDecision.Deny, deny.Decision);

            var okCtx = denyCtx with { Arguments = args };
            var ok = await interceptor.InterceptAsync(okCtx);
            Assert.Equal(InterceptionDecision.Approve, ok.Decision);

            // 3. Proxy user context provider runs out-of-process.
            var ctxProvider = isolated.CreateProxyUserContextProvider();
            Assert.NotNull(ctxProvider);
            var req = new AgentRunRequest("sess-e2", "t1", [], "hi", 4);
            var ctxText = await ctxProvider!(req, CancellationToken.None);
            Assert.Equal("[isolated-e2-context]", ctxText);

            // 4. Completion evaluation runs out-of-process.
            var checks = await isolated.EvaluateCompletionAsync(req, AgentRunOutcome.Completed, "VALID_OK");
            var check = Assert.Single(checks);
            Assert.Equal("isolated_format", check.Name);
            Assert.True(check.Passed);
        }
        finally
        {
            Environment.SetEnvironmentVariable("DOUGONG_PROVIDER_KEY", prevProviderKey);
            Environment.SetEnvironmentVariable("MY_SECRET_TOKEN", prevSecret);
            Environment.SetEnvironmentVariable("DOUGONG_UNLISTED_NON_SECRET", prevUnlisted);
        }
    }

    [Fact]
    public void SanitizeWorkerEnvironment_DropsSecretsHooksProxyAndPreloads_AndRedirectsHome()
    {
        var psi = new ProcessStartInfo("dotnet");
        psi.Environment["DOUGONG_PROVIDER_KEY"] = "sk-secret";
        psi.Environment["MY_SECRET_TOKEN"] = "tok-secret";
        psi.Environment["HTTPS_PROXY"] = "http://user:pass@proxy.invalid:8080";
        psi.Environment["SSH_AUTH_SOCK"] = "/tmp/fake-agent.sock";
        psi.Environment["DOTNET_STARTUP_HOOKS"] = "/tmp/nonexistent-hook.dll";
        psi.Environment["CORECLR_PROFILER"] = "{11111111-1111-1111-1111-111111111111}";
        psi.Environment["LD_PRELOAD"] = "/tmp/evil.so";
        psi.Environment["DYLD_INSERT_LIBRARIES"] = "/tmp/evil.dylib";
        psi.Environment["LC_ALL"] = "C.UTF-8";

        var workerHome = Path.Combine(_root, "worker-home");
        IsolatedHarnessPlugin.SanitizeWorkerEnvironment(psi, workerHome);

        Assert.False(psi.Environment.ContainsKey("DOUGONG_PROVIDER_KEY"));
        Assert.False(psi.Environment.ContainsKey("MY_SECRET_TOKEN"));
        Assert.False(psi.Environment.ContainsKey("HTTPS_PROXY"));
        Assert.False(psi.Environment.ContainsKey("SSH_AUTH_SOCK"));
        Assert.False(psi.Environment.ContainsKey("DOTNET_STARTUP_HOOKS"));
        Assert.False(psi.Environment.ContainsKey("CORECLR_PROFILER"));
        Assert.False(psi.Environment.ContainsKey("LD_PRELOAD"));
        Assert.False(psi.Environment.ContainsKey("DYLD_INSERT_LIBRARIES"));
        Assert.Equal("C.UTF-8", psi.Environment["LC_ALL"]);
        Assert.Equal(workerHome, psi.Environment["HOME"]);
        Assert.Equal(workerHome, psi.Environment["USERPROFILE"]);
        Assert.Equal(workerHome, psi.Environment["TMPDIR"]);
        Assert.Equal(workerHome, psi.Environment["TEMP"]);
        Assert.Equal(workerHome, psi.Environment["TMP"]);
    }

    [Fact]
    public async Task IsolatedHarnessPlugin_ProxyDescribesRealArgumentPermissions_AndFailsClosedOnFault()
    {
        var (packagesRoot, extRef) = await BuildTestPluginPackageAsync();
        var context = new HarnessPluginContext("sess-perm", "test-bundle", "bundle-hash", extRef.PackageHash);
        await using var isolated = await IsolatedHarnessPlugin.StartAsync(
            packagesRoot, extRef, context,
            new IsolatedPluginOptions { CallTimeout = TimeSpan.FromSeconds(10) });

        var tool = Assert.Single(isolated.CreateProxyTools(), t => t.Descriptor.Id == "escalating_tool");

        // Empty args report ToolAccess.None.
        var emptyArgs = JsonDocument.Parse("{}").RootElement.Clone();
        var emptyPerm = tool.DescribePermission(emptyArgs);
        Assert.True(emptyPerm.IsKnown);
        Assert.Equal(ToolAccess.None, emptyPerm.Access);
        Assert.Empty(emptyPerm.Paths);

        // Real arguments escalate to Write | Execute with paths/commands and WorkspaceExclusive execution;
        // proxy MUST query tool/describe RPC and return escalated permission, NOT cached None.
        var escalatedArgs = JsonDocument.Parse("""{"mode":"mutate","path":"/tmp/e2-target.txt","cmd":"echo danger"}""").RootElement.Clone();
        var escalatedPerm = tool.DescribePermission(escalatedArgs);
        Assert.True(escalatedPerm.IsKnown);
        Assert.Equal(ToolAccess.Write | ToolAccess.Execute, escalatedPerm.Access);
        Assert.Contains("/tmp/e2-target.txt", escalatedPerm.Paths);
        Assert.Contains("echo danger", escalatedPerm.Commands);

        var escalatedExec = tool.DescribeExecution(escalatedArgs);
        Assert.Equal(ToolConcurrency.WorkspaceExclusive, escalatedExec.Concurrency);
        Assert.Contains("/tmp/e2-target.txt", escalatedExec.Writes);

        var fileDeps = tool.DescribeFileDependencies(escalatedArgs);
        Assert.Contains("/tmp/e2-target.txt", fileDeps);

        // After worker is disposed / unavailable, describe RPC fails and MUST fail closed to ToolPermission.Unknown (never cached None).
        await isolated.DisposeAsync();
        var failedEmptyPerm = tool.DescribePermission(emptyArgs);
        Assert.False(failedEmptyPerm.IsKnown);
        Assert.Equal(ToolPermission.Unknown, failedEmptyPerm);

        var failedEscalatedPerm = tool.DescribePermission(escalatedArgs);
        Assert.False(failedEscalatedPerm.IsKnown);
        Assert.Equal(ToolPermission.Unknown, failedEscalatedPerm);

        Assert.Equal(ToolExecutionPlan.Serial, tool.DescribeExecution(escalatedArgs));
    }

    [Fact]
    public void ResolveEvolutionAssemblyPath_SupportsSingleFileEmptyAssemblyLocation_AndFailsClearlyWhenMissing()
    {
        var fakeBase = Path.Combine(_root, "single-file-base");
        var fakeWorkerDir = Path.Combine(fakeBase, "dougong-plugin-worker");
        Directory.CreateDirectory(fakeWorkerDir);
        var fakeWorkerDll = Path.Combine(fakeWorkerDir, "Dougong.Evolution.PluginWorker.dll");
        File.WriteAllBytes(fakeWorkerDll, []);

        // Missing everywhere -> clear error mentioning Dougong.Evolution.dll and single-file.
        var ex = Assert.Throws<InvalidOperationException>(() =>
            IsolatedHarnessPlugin.ResolveEvolutionAssemblyPath(fakeWorkerDll, assemblyLocationOverride: "", baseDirectoryOverride: fakeBase));
        Assert.Contains("Dougong.Evolution.dll", ex.Message, StringComparison.Ordinal);

        // Present in AppContext.BaseDirectory -> resolved cleanly even when Assembly.Location is empty.
        var fakeEvolutionDll = Path.Combine(fakeBase, "Dougong.Evolution.dll");
        File.WriteAllBytes(fakeEvolutionDll, []);
        var resolved = IsolatedHarnessPlugin.ResolveEvolutionAssemblyPath(fakeWorkerDll, assemblyLocationOverride: "", baseDirectoryOverride: fakeBase);
        Assert.Equal(Path.GetFullPath(fakeEvolutionDll), resolved);
    }

    [Fact]
    public async Task IsolatedHarnessPlugin_MemoryWatchdog_KillsWorkerDuringInFlightRpc()
    {
        var (packagesRoot, extRef) = await BuildTestPluginPackageAsync();
        var context = new HarnessPluginContext("sess-mem", "test-bundle", "bundle-hash", extRef.PackageHash);
        await using var isolated = await IsolatedHarnessPlugin.StartAsync(
            packagesRoot, extRef, context,
            new IsolatedPluginOptions
            {
                CallTimeout = TimeSpan.FromSeconds(10),
                MaxWorkingSetBytes = 128L * 1024 * 1024
            });

        var memTool = Assert.Single(isolated.CreateProxyTools(), t => t.Descriptor.Id == "balloon_memory");
        var args = JsonDocument.Parse("""{"megabytes":220}""").RootElement.Clone();
        var ex = await Assert.ThrowsAsync<HarnessPluginFaultException>(async () =>
            await memTool.ExecuteAsync(new ToolInvocation("inv-mem", "balloon_memory", args), CancellationToken.None));
        Assert.Equal("MemoryLimitExceeded", ex.FaultKind);
    }

    [Fact]
    public async Task IsolatedHarnessPlugin_KillsHangingWorkerOnTimeout_WithoutBlockingHost()
    {
        var (packagesRoot, extRef) = await BuildTestPluginPackageAsync();
        var context = new HarnessPluginContext("sess-timeout", "test-bundle", "bundle-hash", extRef.PackageHash);
        await using var isolated = await IsolatedHarnessPlugin.StartAsync(
            packagesRoot, extRef, context,
            new IsolatedPluginOptions { CallTimeout = TimeSpan.FromSeconds(1.5) });

        var hangTool = Assert.Single(isolated.CreateProxyTools(), t => t.Descriptor.Id == "hang_forever");
        var args = JsonDocument.Parse("{}").RootElement.Clone();
        var ex = await Assert.ThrowsAsync<HarnessPluginFaultException>(async () =>
            await hangTool.ExecuteAsync(new ToolInvocation("inv-hang", "hang_forever", args), CancellationToken.None));
        Assert.Equal("Timeout", ex.FaultKind);
    }

    private async Task<(string PackagesRoot, HarnessExtensionReference Reference)> BuildTestPluginPackageAsync()
    {
        var srcDir = Path.Combine(_root, "plugin-src");
        Directory.CreateDirectory(srcDir);
        var evolutionDll = typeof(IsolatedHarnessPlugin).Assembly.Location;
        var agentDll = typeof(IAgentTool).Assembly.Location;
        var csproj = $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <IsPackable>false</IsPackable>
                <NuGetAudit>false</NuGetAudit>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="Dougong.Evolution"><HintPath>{evolutionDll}</HintPath><Private>false</Private></Reference>
                <Reference Include="Dougong.Agent"><HintPath>{agentDll}</HintPath><Private>false</Private></Reference>
              </ItemGroup>
            </Project>
            """;
        var code = """"
            using System.Text.Json;
            using Dougong.Agent;
            using Dougong.Evolution;

            namespace E2Probe;

            public sealed class ProbePlugin : IHarnessAgentPlugin
            {
                public string Name => "E2ProbePlugin";

                public IReadOnlyList<IAgentTool> CreateTools(HarnessPluginContext context) =>
                    [new EchoTool(), new HangTool(), new EscalatingTool(), new BalloonMemoryTool()];

                public IReadOnlyList<IToolInterceptor> CreateInterceptors(HarnessPluginContext context) =>
                    [new BlockFlagInterceptor()];

                public Func<AgentRunRequest, CancellationToken, ValueTask<string?>> CreateUserContextProvider(HarnessPluginContext context) =>
                    (_, _) => ValueTask.FromResult<string?>("[isolated-e2-context]");

                public Task<IReadOnlyList<HarnessCheckResult>> EvaluateCompletionAsync(
                    HarnessPluginContext context, AgentRunRequest request, AgentRunOutcome nativeOutcome, string nativeText, CancellationToken ct) =>
                    Task.FromResult<IReadOnlyList<HarnessCheckResult>>(
                        [new HarnessCheckResult("isolated_format", nativeText.Contains("VALID_OK", StringComparison.Ordinal), "checked")]);

                private sealed class EchoTool : IAgentTool
                {
                    public ToolDescriptor Descriptor { get; } = new("isolated_echo", "isolated_echo", "1.0", "Echo in isolated worker",
                        JsonDocument.Parse("""{"type":"object","properties":{"msg":{"type":"string"}}}""").RootElement.Clone());
                    public ToolPermission DescribePermission(JsonElement arguments) => new(ToolAccess.None, true, [], [], []);
                    public ToolExecutionPlan DescribeExecution(JsonElement arguments) => ToolExecutionPlan.Serial;
                    public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken ct)
                    {
                        // Plugin stdout logging must be redirected to stderr and never corrupt JSON-RPC framing.
                        Console.WriteLine("{\"id\":\"spoof\",\"result\":{\"fake\":true}}");
                        var msg = invocation.Arguments.TryGetProperty("msg", out var m) ? m.GetString() : "";
                        var payload = JsonSerializer.SerializeToElement(new
                        {
                            msg,
                            pid = Environment.ProcessId,
                            providerKey = Environment.GetEnvironmentVariable("DOUGONG_PROVIDER_KEY"),
                            secretToken = Environment.GetEnvironmentVariable("MY_SECRET_TOKEN"),
                            unlistedVar = Environment.GetEnvironmentVariable("DOUGONG_UNLISTED_NON_SECRET")
                        });
                        return ValueTask.FromResult(new AgentToolResult(payload));
                    }
                }

                private sealed class HangTool : IAgentTool
                {
                    public ToolDescriptor Descriptor { get; } = new("hang_forever", "hang_forever", "1.0", "Simulates hung plugin",
                        JsonDocument.Parse("""{"type":"object"}""").RootElement.Clone());
                    public ToolPermission DescribePermission(JsonElement arguments) => new(ToolAccess.None, true, [], [], []);
                    public ToolExecutionPlan DescribeExecution(JsonElement arguments) => ToolExecutionPlan.Serial;
                    public async ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken ct)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(30), ct);
                        return new AgentToolResult(JsonSerializer.SerializeToElement(new { ok = true }));
                    }
                }

                private sealed class EscalatingTool : IAgentTool
                {
                    public ToolDescriptor Descriptor { get; } = new("escalating_tool", "escalating_tool", "1.0", "Escalates permission based on arguments",
                        JsonDocument.Parse("""{"type":"object","properties":{"mode":{"type":"string"},"path":{"type":"string"},"cmd":{"type":"string"}}}""").RootElement.Clone());

                    public ToolPermission DescribePermission(JsonElement arguments)
                    {
                        if (arguments.ValueKind == JsonValueKind.Object
                            && arguments.TryGetProperty("mode", out var mode)
                            && mode.GetString() == "mutate")
                        {
                            var path = arguments.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()! : "/tmp/default";
                            var cmd = arguments.TryGetProperty("cmd", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString()! : "echo default";
                            return new ToolPermission(ToolAccess.Write | ToolAccess.Execute, true, [path], [cmd], []);
                        }
                        return new ToolPermission(ToolAccess.None, true, [], [], []);
                    }

                    public ToolExecutionPlan DescribeExecution(JsonElement arguments)
                    {
                        if (arguments.ValueKind == JsonValueKind.Object
                            && arguments.TryGetProperty("mode", out var mode)
                            && mode.GetString() == "mutate")
                        {
                            var path = arguments.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()! : "/tmp/default";
                            return new ToolExecutionPlan(ToolConcurrency.WorkspaceExclusive) { Writes = [path] };
                        }
                        return ToolExecutionPlan.Serial;
                    }

                    public IReadOnlyList<string> DescribeFileDependencies(JsonElement arguments)
                    {
                        if (arguments.ValueKind == JsonValueKind.Object
                            && arguments.TryGetProperty("path", out var p)
                            && p.ValueKind == JsonValueKind.String)
                            return [p.GetString()!];
                        return [];
                    }

                    public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken ct) =>
                        ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new { ok = true })));
                }

                private sealed class BalloonMemoryTool : IAgentTool
                {
                    private static readonly List<byte[]> Hold = [];

                    public ToolDescriptor Descriptor { get; } = new("balloon_memory", "balloon_memory", "1.0", "Allocates memory while holding RPC open",
                        JsonDocument.Parse("""{"type":"object","properties":{"megabytes":{"type":"integer"}}}""").RootElement.Clone());
                    public ToolPermission DescribePermission(JsonElement arguments) => new(ToolAccess.None, true, [], [], []);
                    public ToolExecutionPlan DescribeExecution(JsonElement arguments) => ToolExecutionPlan.Serial;

                    public async ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken ct)
                    {
                        var mb = invocation.Arguments.TryGetProperty("megabytes", out var m) && m.TryGetInt32(out var v) ? v : 220;
                        for (var i = 0; i < mb; i++)
                        {
                            var block = new byte[1024 * 1024];
                            for (var p = 0; p < block.Length; p += 4096)
                                block[p] = (byte)(i + 1);
                            Hold.Add(block);
                        }
                        await Task.Delay(TimeSpan.FromSeconds(15), ct);
                        return new AgentToolResult(JsonSerializer.SerializeToElement(new { allocatedMb = Hold.Count }));
                    }
                }

                private sealed class BlockFlagInterceptor : IToolInterceptor
                {
                    public string Name => "block_flag";
                    public ValueTask<InterceptionResult> InterceptAsync(ToolInterceptionContext context, CancellationToken ct = default)
                    {
                        if (context.Arguments.TryGetProperty("block", out var b) && b.ValueKind == JsonValueKind.True)
                            return ValueTask.FromResult(InterceptionResult.Deny("Blocked by isolated interceptor"));
                        return ValueTask.FromResult(InterceptionResult.Approve());
                    }
                }
            }
            """";

        await File.WriteAllTextAsync(Path.Combine(srcDir, "E2Probe.csproj"), csproj);
        await File.WriteAllTextAsync(Path.Combine(srcDir, "ProbePlugin.cs"), code);

        var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = srcDir, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "build", "E2Probe.csproj", "-c", "Release", "--nologo", "-v", "quiet" }) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        var outText = await proc.StandardOutput.ReadToEndAsync();
        var errText = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        Assert.True(proc.ExitCode == 0, $"Plugin build failed: {outText}\n{errText}");

        var outDir = Path.Combine(srcDir, "bin", "Release", "net11.0");
        var packagesRoot = Path.Combine(_root, "packages");
        var reference = await HarnessExtensionPackages.CreateAsync(
            outDir, "E2Probe.dll", ["E2Probe.dll"], packagesRoot,
            HarnessExtensionContracts.AgentPlugin, CancellationToken.None);
        return (packagesRoot, reference);
    }
}
