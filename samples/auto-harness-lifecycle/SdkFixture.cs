using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dougong.Agent;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

internal static class SdkFixture
{
    internal static async Task<SdkPatchValidationResult> Run(string directory, JsonSerializerOptions json)
    {
        var source = Path.Combine(directory, "source"); Directory.CreateDirectory(source);
        const string initial = "internal static class Value { internal const int Answer = 1; }\n";
        await File.WriteAllTextAsync(Path.Combine(source, "Value.cs"), initial);
        await File.WriteAllTextAsync(Path.Combine(source, "Program.cs"), "return Value.Answer == 2 ? 0 : 1;\n");
        await File.WriteAllTextAsync(Path.Combine(source, ".gitignore"), "bin/\nobj/\n");
        await File.WriteAllTextAsync(Path.Combine(source, "Fixture.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings><IsPackable>false</IsPackable><NuGetAudit>false</NuGetAudit></PropertyGroup></Project>");
        foreach (var args in new[] { new[] { "init", "-q" }, ["config", "user.email", "fixture@example.invalid"], ["config", "user.name", "Fixture"], ["add", "."], ["-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "commit", "-qm", "isolated SDK regression fixture"] }) await Git(source, args);
        var commit = (await Git(source, ["rev-parse", "HEAD"])).Trim();
        var validator = new SdkPatchValidator(Path.Combine(directory, "validation"));
        var pinned = await validator.CaptureSourceAsync(source, commit, ["Value.cs"]);
        var wip = initial + "// Uncommitted local work must stay untouched.\n";
        await File.WriteAllTextAsync(Path.Combine(source, "Value.cs"), wip);
        var status = await Git(source, ["status", "--porcelain"]);
        var logPath = Path.Combine(directory, "probe.jsonl");
        await using var log = await JsonlAgentStore.OpenAsync(logPath, "sdk-probe");
        var dispatcher = new ToolDispatcher(new Approver(), store: log, sessionId: "sdk-probe"); dispatcher.Register(new SourceProbe(pinned));
        using var probeClient = new ProbeClient();
        var runtime = new LoopAgentRuntime(probeClient, dispatcher, new FixedStoreAccessor(log));
        await foreach (var _ in runtime.RunAsync(new("sdk-probe", "probe", [], "Check the pinned fixture SDK declaration against expected Answer=2.", 3))) { }
        long target = 0;
        await foreach (var record in log.ReadCommittedAsync()) if (record.Kind == StoreRecordKind.ModelResponse) target = record.Sequence;
        using var feedback = new JsonlMessageFeedbackStore(JsonlMessageFeedbackStore.PathFor(logPath));
        await feedback.PutAsync(new(target, FeedbackRating.Negative, "Fixture source probe and expected regression contract disagree", FeedbackCategory.TaskResult));
        using var codeClient = new CodeClient();
        var intake = new AutoHarnessIntake(Path.Combine(directory, "intake"), new SdkDiagnosis(), sdkPlanner: new ChatSdkPatchPlanner(codeClient, pinned));
        var item = (await intake.ProcessAsync(log, feedback, new("sdk-fixture-diagnosis-v1"))).Items.Single();
        if (item.Outcome != HarnessIntakeOutcome.ReviewReady || !item.RequiresCodeReview) throw new InvalidOperationException("SDK patch planning failed.");
        var proposal = JsonSerializer.Deserialize<HarnessChangeProposal>(await File.ReadAllTextAsync(Path.Combine(item.Directory, "proposal.json")), json)!;
        var result = await validator.ValidateAsync(new(source, commit, ["Value.cs"], [
            new("build", "dotnet", ["build", "Fixture.csproj", "--nologo", "-v", "quiet"]),
            new("regression", "dotnet", ["run", "--project", "Fixture.csproj", "--no-build"], BaselineExpectedExitCode: 1),
        ]), proposal.Changes.Single().Content);
        if (result.Outcome != SdkPatchValidationOutcome.ReviewReady || !result.ImprovementObserved) throw new InvalidOperationException("SDK fixture patch did not pass repository validation.");
        if (await File.ReadAllTextAsync(Path.Combine(source, "Value.cs")) != wip || await Git(source, ["status", "--porcelain"]) != status)
            throw new InvalidOperationException("Source working tree was modified.");
        return result;
    }
    private static async Task<string> Git(string directory, string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        foreach (var key in start.Environment.Keys.ToArray())
        {
            if (key.StartsWith("GIT_CONFIG", StringComparison.OrdinalIgnoreCase)) continue;
            if (new[] { "KEY", "TOKEN", "SECRET" }.Any(s => key.Contains(s, StringComparison.OrdinalIgnoreCase))) start.Environment.Remove(key);
        }
        using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(); if (process.ExitCode != 0) throw new IOException("Fixture git command failed: " + await stderr); return await stdout;
    }
    private sealed class SourceProbe(SdkPatchSource source) : IAgentTool
    {
        public ToolDescriptor Descriptor { get; } = new("source_probe", "source_probe", "1", "Check a fixed pinned SDK fixture declaration", JsonSerializer.SerializeToElement(new { type = "object", properties = new { }, additionalProperties = false }));
        public ToolPermission DescribePermission(JsonElement args) => new(ToolAccess.None, true, [], [], []);
        public ToolExecutionPlan DescribeExecution(JsonElement args) => ToolExecutionPlan.Serial;
        public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation i, CancellationToken ct)
        {
            var text = source.Files["Value.cs"]; var actual = int.Parse(Regex.Match(text, @"Answer = (\d+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            return ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new { expected = 2, actual, passed = actual == 2,
                source.BaseCommit, sourceHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))) })));
        }
    }
    private sealed class SdkDiagnosis : IHarnessDiagnoser
    {
        public Task<HarnessDiagnosis> DiagnoseAsync(HarnessEvidence e, CancellationToken ct)
        {
            var probe = e.Records.Single(r => r.Kind == StoreRecordKind.ToolCallCompleted);
            using var content = JsonDocument.Parse(probe.Payload.GetProperty("content").GetString()!);
            if (content.RootElement.GetProperty("passed").GetBoolean()) throw new InvalidOperationException("Fixture did not reproduce the source contract failure.");
            return Task.FromResult(new HarnessDiagnosis(HarnessRoute.Sdk, "Pinned fixture SDK source contradicts the executable regression contract; propose a code patch for review.", [probe.Sequence]));
        }
    }
    private sealed class Approver : IToolApprover
    { public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest r, CancellationToken ct = default) => ValueTask.FromResult(ToolApprovalDecision.Allow("Read-only pinned source fixture probe")); }
    private abstract class Client : IChatClient
    {
        public virtual Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public virtual IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type type, object? key = null) => null;
        public void Dispose() { }
    }
    private sealed class ProbeClient : Client
    {
        private int _calls;
        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            if (++_calls == 1) yield return new(ChatRole.Assistant, [new FunctionCallContent("probe", "source_probe", new Dictionary<string, object?>())]);
            else yield return new(ChatRole.Assistant, "The pinned fixture source violates the expected answer contract.");
        }
    }
    private sealed class CodeClient : Client
    {
        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            using var request = JsonDocument.Parse(messages.Last().Text);
            var original = request.RootElement.GetProperty("source").GetProperty("files").GetProperty("Value.cs").GetString()!;
            var patch = "diff --git a/Value.cs b/Value.cs\n--- a/Value.cs\n+++ b/Value.cs\n@@ -1 +1 @@\n-" + original.TrimEnd('\n') + "\n+" + original.Replace("Answer = 1", "Answer = 2", StringComparison.Ordinal).TrimEnd('\n') + "\n";
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, JsonSerializer.Serialize(new
            { hypothesis = "Fix the pinned fixture declaration to satisfy the known regression", evidenceSequences = request.RootElement.GetProperty("diagnosis").GetProperty("evidenceSequences"), patch }))));
        }
    }
}
