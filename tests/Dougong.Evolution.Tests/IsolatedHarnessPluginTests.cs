using System.Diagnostics;
using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution.Tests;

public sealed class IsolatedHarnessPluginTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dougong-e2-tests-" + Guid.NewGuid().ToString("N"));

    public IsolatedHarnessPluginTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public async Task IsolatedHarnessPlugin_ExecutesOutOfProcess_StripsSecrets_AndSupportsFullPluginSurface()
    {
        var (packagesRoot, extRef) = await BuildTestPluginPackageAsync();
        var prevProviderKey = Environment.GetEnvironmentVariable("DOUGONG_PROVIDER_KEY");
        var prevSecret = Environment.GetEnvironmentVariable("MY_SECRET_TOKEN");
        var prevProxy = Environment.GetEnvironmentVariable("HTTPS_PROXY");
        var prevSsh = Environment.GetEnvironmentVariable("SSH_AUTH_SOCK");
        var prevHook = Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS");
        Environment.SetEnvironmentVariable("DOUGONG_PROVIDER_KEY", "sk-host-secret-never-leak");
        Environment.SetEnvironmentVariable("MY_SECRET_TOKEN", "tok-host-secret-never-leak");
        Environment.SetEnvironmentVariable("HTTPS_PROXY", "http://user:pass@proxy.invalid:8080");
        Environment.SetEnvironmentVariable("SSH_AUTH_SOCK", "/tmp/fake-agent.sock");
        Environment.SetEnvironmentVariable("DOTNET_STARTUP_HOOKS", "/tmp/nonexistent-hook.dll");
        try
        {
            var context = new HarnessPluginContext("sess-e2", "test-bundle", "bundle-hash", extRef.PackageHash);
            await using var isolated = await IsolatedHarnessPlugin.StartAsync(
                packagesRoot, extRef, context,
                new IsolatedPluginOptions { CallTimeout = TimeSpan.FromSeconds(10) });

            Assert.Equal("E2ProbePlugin", isolated.PluginName);
            Assert.NotNull(isolated.WorkerProcessId);
            Assert.NotEqual(Environment.ProcessId, isolated.WorkerProcessId);

            // 1. Proxy tool executes in child process, ignores plugin Console.WriteLine noise, and cannot see stripped host secrets/hooks.
            var tools = isolated.CreateProxyTools();
            var echoTool = Assert.Single(tools, t => t.Descriptor.Id == "isolated_echo");
            var args = JsonDocument.Parse("""{"msg":"hello-e2"}""").RootElement.Clone();
            var result = await echoTool.ExecuteAsync(new ToolInvocation("inv-1", "isolated_echo", args), CancellationToken.None);
            Assert.Equal("hello-e2", result.Content.GetProperty("msg").GetString());
            Assert.NotEqual(Environment.ProcessId, result.Content.GetProperty("pid").GetInt32());
            Assert.Equal(isolated.WorkerProcessId, result.Content.GetProperty("pid").GetInt32());
            Assert.Equal(JsonValueKind.Null, result.Content.GetProperty("providerKey").ValueKind);
            Assert.Equal(JsonValueKind.Null, result.Content.GetProperty("secretToken").ValueKind);
            Assert.Equal(JsonValueKind.Null, result.Content.GetProperty("httpsProxy").ValueKind);
            Assert.Equal(JsonValueKind.Null, result.Content.GetProperty("sshSock").ValueKind);
            Assert.Equal(JsonValueKind.Null, result.Content.GetProperty("startupHooks").ValueKind);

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
            Environment.SetEnvironmentVariable("HTTPS_PROXY", prevProxy);
            Environment.SetEnvironmentVariable("SSH_AUTH_SOCK", prevSsh);
            Environment.SetEnvironmentVariable("DOTNET_STARTUP_HOOKS", prevHook);
        }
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
                    [new EchoTool(), new HangTool()];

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
                            httpsProxy = Environment.GetEnvironmentVariable("HTTPS_PROXY"),
                            sshSock = Environment.GetEnvironmentVariable("SSH_AUTH_SOCK"),
                            startupHooks = Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS")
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
