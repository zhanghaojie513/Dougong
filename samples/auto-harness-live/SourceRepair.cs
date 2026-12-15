using Dougong.Ai;
using Dougong.Evolution;
using System.Text.Json;

internal static class SourceRepair
{
    internal static async Task RunAsync(string repo, string commit, string? remoteTip)
    {
        var root = Path.Combine(repo, "artifacts", "auto-harness-sdk");
        var config = ChatClientFactory.FromEnvironment() ?? throw new InvalidOperationException("Provider required.");
        if (config.Protocol != ChatProtocol.AnthropicMessages || string.IsNullOrWhiteSpace(config.ApiKey))
            throw new InvalidOperationException("Expected Anthropic with credentials.");
        using var http = new HttpClient(new Wire());
        using var model = ChatClientFactory.Create(config, http);
        var validator = new SdkPatchValidator(Path.Combine(root, "patches"));
        var campaign = new SdkSourceCampaign(model, validator, Usage.Measure);
        var plan = new SdkPatchValidationPlan(repo, commit, ["src/Dougong.Evolution/HarnessAutonomy.cs"],
        [
            new("build","dotnet",["build","tests/Dougong.Evolution.Tests","-c","Release","-p:NuGetAudit=false"],TimeoutSeconds:120),
            new("trace","dotnet",["tests/Dougong.Evolution.Tests/bin/Release/net11.0/Dougong.Evolution.Tests.dll",
                "-class","Dougong.Evolution.Tests.HarnessEvidenceRegressionTests"],1),
            new("guards","dotnet",["tests/Dougong.Evolution.Tests/bin/Release/net11.0/Dougong.Evolution.Tests.dll",
                "-class","Dougong.Evolution.Tests.AutoHarnessTests","-class","Dougong.Evolution.Tests.HarnessEvolutionTests"]),
            new("suite","dotnet",["tests/Dougong.Evolution.Tests/bin/Release/net11.0/Dougong.Evolution.Tests.dll"],1,0,120)
        ]);
        var log = await File.ReadAllTextAsync(Path.Combine(root, "trace-regression.log"));
        var lines = log.Split('\n').Where(line => line.Contains("[FAIL]") || line.Contains("Exception :") ||
            line.Contains("Expected:") || line.Contains("Actual:")).Select(line => line.Trim());
        var failures = new Dictionary<string, string>
        {
            ["trace"] = string.Join("\n", lines) +
                "\nIn HarnessTraceDiagnosis.Analyze accept trace and Trace wrappers. Missing or malformed optional traces must fall back to host checks (failed-contract), including null call lists and null elements. Retain valid signals."
        };
        ISdkPatchDelivery? delivery = remoteTip == null ? null :
            new GitHubDraftDelivery(repo, "zhanghaojie513/Dougong", "main", commit, remoteTip,
                "feat(evolution): 接通跨业务验收、持续监控和 SDK 补丁交付",
                """
                ## 改动
                - 用原始 Bundle 和已验证候选做跨业务配对，每个保留业务独立执行资源和行为门槛。
                - 按会话绑定和版本收集宿主评分，支持重启、自动优化和健康回滚。
                - 接入 SDK 定位编辑、双克隆验证和 GitHub 草稿交付。

                ## 验证
                - 同一份 API 文档导出策略迁移到汇率和节假日数据，原版共通过 3/4，候选通过 4/4。
                - 以可选轨迹缺失字段、类型异常及默认序列化字段大小写为真实回归。最后一个提交由模型生成，发布前在独立克隆执行编译、回归和全套 Evolution 测试。
                """);
        var result = await campaign.RunAsync(plan, failures, 32000, delivery);
        Console.WriteLine(JsonSerializer.Serialize(new { result.Validation.Outcome, result.Validation.Directory, result.Usage, result.PullRequest }));
        if (result.Validation.Outcome != SdkPatchValidationOutcome.ReviewReady) Environment.ExitCode = 2;
    }
}
