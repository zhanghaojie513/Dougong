using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Tests;

public sealed class SdkSourceCampaignTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "sdk-source-" + Guid.NewGuid().ToString("N"));
    private sealed class Model(bool compileFailure = false) : IChatClient
    {
        internal int Calls;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Calls > 1)
            {
                var feedback = messages.Last();
                var call = Assert.Single(feedback.Contents.OfType<FunctionResultContent>());
                Assert.Equal(call.CallId, feedback.AdditionalProperties!["tool_call_id"]);
                Assert.Contains("rejected", feedback.Text);
                Assert.Equal("propose_edits", feedback.AdditionalProperties["name"]);
            }
            var arguments = new Dictionary<string, object?>
            {
                ["hypothesis"] = "Correct the observed value",
                ["evidenceIds"] = new[] { Calls == 1 && !compileFailure ? "TestMethod" : "regression" },
                ["edits"] = new[] { new { path = "Value.cs", before = Calls == 2 && !compileFailure ? "missing anchor" : "Answer = 1", after = Calls == 1 && compileFailure ? "Answer = ;" : "Answer = 2" } }
            };
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
                [new FunctionCallContent("id-" + Calls, "propose_edits", arguments)]))
                { Usage = new UsageDetails { TotalTokenCount = 10 } });
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type type, object? key = null) => null;
            public void Dispose() { }
    }

    private async Task<SdkPatchValidationPlan> Plan()
    {
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "Value.cs"), "static class Value { public const int Answer = 1; }\n");
        await File.WriteAllTextAsync(Path.Combine(root, "Program.cs"), "return Value.Answer == 2 ? 0 : 1;\n");
        await File.WriteAllTextAsync(Path.Combine(root, ".gitignore"), "bin/\nobj/\n");
        await File.WriteAllTextAsync(Path.Combine(root, "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType><NuGetAudit>false</NuGetAudit></PropertyGroup></Project>");
        foreach (var args in new string[][] { ["init", "-q"], ["add", "."], ["-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "commit", "-qm", "baseline"] })
            await Git(args);
        var commit = await Git("rev-parse", "HEAD");
        return new(root, commit, ["Value.cs"],
            [new("build", "dotnet", ["build", "App.csproj", "-v", "quiet"]),
             new("regression", "dotnet", ["bin/Debug/net11.0/App.dll"], 1)]);
    }
    private async Task<string> Git(params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        await error;
        return (await output).Trim();
    }
    [Fact]
    public async Task SchemaAndAnchorRejectionsAreChargedAndCorrectedBeforeAnyPatchExecutes()
    {
        var plan = await Plan();
        var validationRoot = Path.Combine(root, "validation");
        using var model = new Model();
        var result = await new SdkSourceCampaign(model, new(validationRoot), u => new(u.TotalTokenCount, null, "PLAN"))
            .RunAsync(plan, new Dictionary<string, string> { ["regression"] = "Answer must equal 2" }, 40);
        Assert.Equal(3, model.Calls);
        Assert.Equal(30, result.Usage.Tokens);
        Assert.Equal(SdkPatchValidationOutcome.ReviewReady, result.Validation.Outcome);
        var generation = Assert.Single(Directory.GetDirectories(validationRoot, "generation-*"));
        Assert.Equal(3, Directory.GetFiles(generation, "response-*.json").Length);
        Assert.Equal(2, Directory.GetFiles(generation, "rejected-*.json").Length);
        Assert.Contains("Answer = 1", await File.ReadAllTextAsync(Path.Combine(root, "Value.cs")));
    }
    [Fact]
    public async Task BudgetExhaustionPreservesRejectedUsageWithoutExecutingChecks()
    {
        var plan = await Plan();
        var validationRoot = Path.Combine(root, "validation");
        using var model = new Model();
        await Assert.ThrowsAsync<InvalidDataException>(() => new SdkSourceCampaign(model, new(validationRoot),
            u => new(u.TotalTokenCount, null, "PLAN")).RunAsync(plan, new Dictionary<string, string> { ["regression"] = "bad value" }, 15));
        Assert.Equal(2, model.Calls);
        var generation = Assert.Single(Directory.GetDirectories(validationRoot));
        using var record = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(generation, "response-02.json")));
        Assert.Equal(20, record.RootElement.GetProperty("total").GetProperty("tokens").GetInt64());
        Assert.Empty(Directory.GetFiles(validationRoot, "candidate.diff", SearchOption.AllDirectories));
    }
        [Fact]
    public async Task CompilerFeedbackCorrectsTheCompleteEditAgainstOriginalSource()
    {
        var plan = await Plan();
        using var model = new Model(compileFailure: true);
        var validationRoot = Path.Combine(root, "validation");
        var result = await new SdkSourceCampaign(model, new(validationRoot), u => new(u.TotalTokenCount, null, "PLAN"))
            .RunAsync(plan, new Dictionary<string, string> { ["regression"] = "bad value" }, 40);
        Assert.Equal(2, model.Calls);
        Assert.Equal(20, result.Usage.Tokens);
        Assert.Equal(SdkPatchValidationOutcome.ReviewReady, result.Validation.Outcome);
        var generation = Assert.Single(Directory.GetDirectories(validationRoot, "generation-*"));
        Assert.Single(Directory.GetFiles(generation, "check-rejected-*.json"));
        Assert.Equal(2, Directory.GetFiles(validationRoot, "candidate.diff", SearchOption.AllDirectories).Length);
    }
    public void Dispose() { OwnedTestDirectory.Delete(root); }
}
