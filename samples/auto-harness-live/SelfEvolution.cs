using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using Dougong.Ai;
using Dougong.Agent;
using Dougong.Evolution;

internal static class SelfEvolution
{
    internal static async Task Deliver(string repo, string id, string remoteTip)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, @"\A[a-z0-9-]{1,64}\z"))
            throw new ArgumentException(nameof(id));
        var path = Path.Combine(repo, "artifacts/self60", id, "delivery/goals", id, "result.json");
        var result = JsonSerializer.Deserialize<HarnessGoalResult>(await File.ReadAllBytesAsync(path), JsonSerializerOptions.Web);
        if (result?.Meta is not { Validation: { Outcome: SdkPatchValidationOutcome.ReviewReady } validation } ||
            result.Commit != remoteTip || result.Id != id || !validation.Checks.Any(c => c.Name == "reserved" && c.Phase == "candidate"))
            throw new InvalidDataException("Expected verified goal on approved remote tip.");
        var facts = validation.Checks.Select(c => $"- {c.Phase} / {c.Name} → exit {c.ExitCode}");
        var delivery = new GitHubDraftDelivery(repo, "zhanghaojie513/Dougong", "main", remoteTip, remoteTip,
            "fix(agent): keep UTF-16 surrogate pairs intact when truncating session titles",
            "## Auto Harness 自主优化\n\n" + result.Meta.Hypothesis +
            "\n\n模型根据开发组的失败输出生成补丁。冻结修改后，在两个新克隆中比较公开文本接口的 UTF-8 编码结果，并运行全套测试。独立输入使用不同的前缀、长度和增补字符。检查范围仅覆盖编码完整性，复合字素与空白排版仍需审阅。\n\n" +
            string.Join("\n", facts));
        Console.WriteLine(await delivery.DeliverAsync(validation, CancellationToken.None));
    }

    // This host probes the public unary text APIs of its own Agent assembly.
    // It deliberately uses the clone's build, not the assembly hosting the experiment.
    internal static int Probe(bool held)
    {
        var dll = Directory.GetFiles("src", "Dougong.Agent.dll", SearchOption.AllDirectories)
            .Single(p => p.Replace('\\', '/').EndsWith("/Dougong.Agent/bin/Release/net11.0/Dougong.Agent.dll", StringComparison.Ordinal));
        var context = new AssemblyLoadContext("probe", isCollectible: true);
        var assembly = context.LoadFromAssemblyPath(Path.GetFullPath(dll));
        var methods = assembly.GetExportedTypes().SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public))
            .Where(m => m.ReturnType == typeof(string) && !m.ContainsGenericParameters &&
                m.GetParameters() is [var p] && p.ParameterType == typeof(string)).ToArray();
        var failures = 0;
        var tested = 0;
        var encoding = new UTF8Encoding(false, true);
        foreach (var method in methods)
        {
            var invoke = method.CreateDelegate<Func<string, string>>();
            foreach (var size in Enumerable.Range(0, held ? 96 : 48))
            {
                var prefix = new string(held ? '表' : 'a', size);
                var input = prefix + (held ? "𠀀📖记录" : "🌍hello");
                var output = invoke(input);
                if (output == null) throw new InvalidDataException("No text output");
                tested++;
                try { _ = encoding.GetBytes(output); }
                catch (EncoderFallbackException)
                {
                    Console.WriteLine($"{method.DeclaringType!.FullName}.{method.Name} failed UTF-8 encoding for valid text {input}: unpaired surrogate in output.");
                    failures++;
                }
            }
        }
        Console.WriteLine($"methods={methods.Length} cases={tested} failures={failures}");
        return tested == 0 ? 2 : failures == 0 ? 0 : 1;
    }

    internal static async Task Run(string repo, string mode, string id)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, @"\A[a-z0-9-]{1,64}\z"))
            throw new ArgumentException(nameof(id));
        var configPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".dougong-desktop", "provider-config.json");
        using var settings = JsonDocument.Parse(await File.ReadAllBytesAsync(configPath));
        var provider = settings.RootElement;
        if (provider.GetProperty("protocol").GetString() != "anthropic" ||
            provider.GetProperty("model").GetString() != "glm-5.3-flash" ||
            provider.GetProperty("baseUrl").GetString()?.TrimEnd('/') != "https://open.bigmodel.cn/api/anthropic")
            throw new InvalidOperationException("Unexpected provider.");
        var config = new ChatProviderConfig { Name = "study", Protocol = ChatProtocol.AnthropicMessages,
            Model = "glm-5.3-flash", BaseUrl = "https://open.bigmodel.cn/api/anthropic",
            ApiKey = provider.GetProperty("apiKey").GetString() };
        using var http = new HttpClient(new Wire());
        using var model = ChatClientFactory.Create(config, http);
        var root = Directory.CreateDirectory(Path.Combine(repo, "artifacts/self60", id)).FullName;
        var store = new HarnessBundleStore(Path.Combine(root, "store"));
        const string tool = "read_inventory";
        var files = new Dictionary<string,string>();
        var inputs = new Dictionary<string,JsonElement>();
        var host = new ReleaseHost(root, model, files, inputs, tool);
        var engine = new AutoHarness(store, model, host, Usage.Measure, Path.Combine(root, "delivery"));
        HarnessGoal goal;
        if (mode == "meta")
        {
            var runner = typeof(SelfEvolution).Assembly.Location;
            goal = new(id, "Preserve valid Unicode in Agent text outputs while retaining existing behavior and size limits.")
            {
                Source = new(repo, [
                    new("build", "dotnet", ["build", "src/Dougong.Agent", "-c", "Release", "-p:NuGetAudit=false"], TimeoutSeconds: 120),
                    new("public-text", "dotnet", [runner, "self-probe", "development"], 1)
                ], [
                    new("reserved", "dotnet", [runner, "self-probe", "reserved"], 1),
                    new("solution", "dotnet", ["build", "Dougong.slnx", "-c", "Release"], TimeoutSeconds: 120),
                    new("suite", "dotnet", ["test", "--solution", "Dougong.slnx", "-c", "Release", "--no-build"], TimeoutSeconds: 120)
                ])
            };
        }
        else
        {
            var catalogDirs = Directory.GetDirectories(Path.Combine(repo, "src"), "Dougong.*")
                .Order(StringComparer.Ordinal).Where(d => Directory.GetFiles(d, "*.cs").Length >= 4);
            var components = mode == "transfer" ? catalogDirs.Skip(6) : catalogDirs.Take(6);
            foreach (var dir in components)
            {
                var name = Path.GetFileName(dir);
                var data = Directory.GetFiles(dir, "*.cs").Order(StringComparer.Ordinal).Take(16)
                    .Select(p => new { file = Path.GetFileName(p), bytes = new FileInfo(p).Length,
                        lines = File.ReadLines(p).Count(), declarations = File.ReadLines(p).Count(l => l.StartsWith("public ", StringComparison.Ordinal)) });
                var path = Path.Combine(root, name + ".json");
                if (!File.Exists(path)) await File.WriteAllBytesAsync(path, JsonSerializer.SerializeToUtf8Bytes(data));
                files.Add(name, path);
                inputs.Add(name, Manifest.Read(path, name));
            }
            var tasks = files.Keys.Select(k => new HarnessEvaluationTask(k,
                $"Read the {k} inventory once. Return its complete JSON verbatim, with no commentary or Markdown.")).ToArray();
            if (mode == "transfer")
            {
                var prior = JsonSerializer.Deserialize<HarnessGoalResult>(await File.ReadAllBytesAsync(
                    Path.Combine(root, "delivery/goals", id, "result.json")), JsonSerializerOptions.Web)!;
                var comparison = await new HarnessEvolutionEngine(store,
                    new AutonomousHarnessPlanner(model, Usage.Measure, "PLAN", [tool]), host)
                    .EvaluateTransferAsync(prior.Expert!.Evaluation.RunId, "development", "fresh-inventory", "agent-goal",
                        tasks, tasks.Select(t => t.Id).ToArray(),
                        tasks.ToDictionary(t => t.Id,t => t.Id.Split('.').Last().ToLowerInvariant()));
                Console.WriteLine(JsonSerializer.Serialize(comparison));
                return;
            }
            const string nameOfBundle = "inventory";
            var baseline = await store.ImportAsync(new(nameOfBundle, [
                new(HarnessAssetKind.SystemPrompt,"main","Use the registered tools to answer accurately."),
                new(HarnessAssetKind.ContextPolicy,"context",JsonSerializer.Serialize(new HarnessContextPolicy(64000,4096))),
                new(HarnessAssetKind.ToolPolicy,"tools",JsonSerializer.Serialize(new HarnessToolPolicy([tool]))),
                new(HarnessAssetKind.CompletionCheck,"checks",JsonSerializer.Serialize(new HarnessCompletionPolicy(["source","json","integrity"])))
            ]));
            if (await store.GetActiveAsync(nameOfBundle) == null) await store.ActivateAsync(baseline,0,"Isolated baseline");
            goal = new(id,"Reduce the cost of exporting exact source inventories without losing any fields or records.")
            {
                BundleName = nameOfBundle, Currency = "PLAN", ExportableTools = [tool],
                Examples = tasks,
                Objective = HarnessOptimizationObjective.ResourceEfficiency, Promotion = HarnessPromotionMode.Automatic
            };
        }
        var result = await engine.RunGoalAsync(goal);
        Console.WriteLine(JsonSerializer.Serialize(new { result.Stage, result.Commit, result.Expert?.Evaluation,
            result.Expert?.PackageHash, result.Meta?.Usage, result.Meta?.Hypothesis, result.Meta?.Validation.Directory }));
        if (result.Expert is { Package: { } package, Activation: { } active })
        {
            var imported = new HarnessBundleStore(Path.Combine(root,"consumer"));
            var version = await imported.ImportPackageAsync(package, result.Expert.PackageHash!);
            if (version != active.Version) throw new InvalidDataException("Package binding mismatch");
            if (await imported.GetActiveAsync(version.Name) == null)
                await imported.ActivateAsync(version, 0, "Fresh consumer");
            if (File.Exists(Path.Combine(root, "consumer.json"))) return;
            var session = await imported.BindSessionAsync("acceptance", version.Name);
            var task = goal.Examples.First();
            var usage = new Usage(model);
            var run = await session.RunWorkflowAsync(new("acceptance","export",[],task.Prompt,12), usage,
                [new Inspector(tool,new() { [task.Id]=files[task.Id] })],new Approve(), authorizeOutput:r=>r.ToolId==tool);
            var passed = run.Trace.Outcome == AgentRunOutcome.Completed && run.Trace.Calls.Count == 1 &&
                JsonElement.DeepEquals(JsonDocument.Parse(run.Output).RootElement, inputs[task.Id]);
            await File.WriteAllTextAsync(Path.Combine(root,"consumer.json"),JsonSerializer.Serialize(new { passed, version, run.Trace, usage.Bills }));
            Console.WriteLine($"Loaded package: {passed}");
        }
    }
}
