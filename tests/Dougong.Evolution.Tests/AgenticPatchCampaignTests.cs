using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Tests;

public sealed class AgenticPatchCampaignTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "agentic-patch-tests-" + Guid.NewGuid().ToString("N"));
    private string Source => Path.Combine(_root, "source");

    private static async Task<(int Code, string Text)> Git(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await stdout + await stderr);
    }

    private async Task<string> SetupDotnetFixtureAsync()
    {
        Directory.CreateDirectory(Source);
        await File.WriteAllTextAsync(Path.Combine(Source, "Value.cs"),
            "internal static class Value\n{\n    internal static int Compute() => 1;\n}\n");
        await File.WriteAllTextAsync(Path.Combine(Source, "Helper.cs"),
            "internal static class Helper\n{\n    internal const int Expected = 2;\n}\n");
        await File.WriteAllTextAsync(Path.Combine(Source, "Program.cs"),
            "var actual = Value.Compute();\nif (actual != Helper.Expected)\n{\n    Console.Error.WriteLine($\"Expected {Helper.Expected} but got {actual}\");\n    return 1;\n}\nConsole.WriteLine(\"OK\");\nreturn 0;\n");
        await File.WriteAllTextAsync(Path.Combine(Source, ".gitignore"), "bin/\nobj/\n");
        await File.WriteAllTextAsync(Path.Combine(Source, "Fixture.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings><IsPackable>false</IsPackable><NuGetAudit>false</NuGetAudit></PropertyGroup></Project>");
        foreach (var args in new[]
        {
            new[] { "init", "-q" },
            ["config", "user.email", "fixture@example.invalid"],
            ["config", "user.name", "Fixture"],
            ["add", "."],
            ["-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "commit", "-qm", "fixture"]
        })
            Assert.Equal(0, (await Git(Source, args)).Code);
        return (await Git(Source, "rev-parse", "HEAD")).Text.Trim();
    }

    private async Task<string> SetupFastFixtureAsync()
    {
        Directory.CreateDirectory(Source);
        await File.WriteAllTextAsync(Path.Combine(Source, "target.txt"), "status=broken\n");
        await File.WriteAllTextAsync(Path.Combine(Source, "readonly.txt"), "expected=fixed\n");
        await File.WriteAllTextAsync(Path.Combine(Source, "check.sh"),
            "#!/usr/bin/env sh\ngrep -qx 'status=fixed' target.txt\n");
        foreach (var args in new[]
        {
            new[] { "init", "-q" },
            ["config", "user.email", "fixture@example.invalid"],
            ["config", "user.name", "Fixture"],
            ["add", "."],
            ["-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "commit", "-qm", "fixture"]
        })
            Assert.Equal(0, (await Git(Source, args)).Code);
        return (await Git(Source, "rev-parse", "HEAD")).Text.Trim();
    }

    private SdkPatchValidationPlan DotnetPlan(string commit) => new(Source, commit, ["Value.cs"], [
        new("build", "dotnet", ["build", "Fixture.csproj", "--nologo", "-v", "quiet"]),
        new("regression", "dotnet", ["run", "--project", "Fixture.csproj", "--no-build"], BaselineExpectedExitCode: 1)
    ]);

    private SdkPatchValidationPlan FastPlan(string commit) => new(Source, commit, ["target.txt"], [
        new("verify", "git", ["grep", "-q", "-E", "^status=fixed$", "--", "target.txt"], BaselineExpectedExitCode: 1)
    ]);

    private static HarnessResourceUsage Meter(UsageDetails u) => new(u.TotalTokenCount, 0.001m, "USD");

    [Fact]
    public async Task Agentic_loop_explores_iterates_through_failure_and_passes_two_clone_validation()
    {
        var commit = await SetupDotnetFixtureAsync();
        await File.WriteAllTextAsync(Path.Combine(Source, "Value.cs"), "// dirty uncommitted local work\n");
        var dirtyStatus = (await Git(Source, "status", "--porcelain")).Text;

        var client = new ScriptedToolClient(
        [
            // Round 1: explore repo beyond AllowedFiles
            [
                Call("c1", "list_files", new { }),
                Call("c2", "search_code", new { query = "Expected" }),
                Call("c3", "read_file", new { path = "Helper.cs", startLine = 1, endLine = 20 }),
                Call("c4", "read_file", new { path = "Value.cs", startLine = 1, endLine = 20 })
            ],
            // Round 2: reproduce baseline failure
            [
                Call("c5", "run_check", new { name = "build" }),
                Call("c6", "run_check", new { name = "regression" })
            ],
            // Round 3: wrong first edit (99 instead of 2) + run checks
            [
                Call("c7", "edit_file", new { path = "Value.cs", before = "internal static int Compute() => 1;", after = "internal static int Compute() => 99;" }),
                Call("c8", "run_check", new { name = "build" }),
                Call("c9", "run_check", new { name = "regression" })
            ],
            // Round 4: premature submit must be rejected because regression failed on current diff
            [
                Call("c10", "submit_patch", new { hypothesis = "Wrong constant", evidenceIds = new[] { "regression" } })
            ],
            // Round 5: fix based on observed error + review diff + re-run both checks
            [
                Call("c11", "edit_file", new { path = "Value.cs", before = "internal static int Compute() => 99;", after = "internal static int Compute() => 2;" }),
                Call("c12", "show_diff", new { }),
                Call("c13", "run_check", new { name = "build" }),
                Call("c14", "run_check", new { name = "regression" })
            ],
            // Round 6: submit verified patch
            [
                Call("c15", "submit_patch", new { hypothesis = "Return Helper.Expected (2) from Value.Compute().", evidenceIds = new[] { "regression" } })
            ]
        ]);

        var delivery = new RecordingDelivery();
        var validator = new SdkPatchValidator(Path.Combine(_root, "validation"));
        var campaign = new AgenticPatchCampaign(client, validator, Meter);

        var result = await campaign.RunAsync(
            DotnetPlan(commit),
            new Dictionary<string, string> { ["regression"] = "Program exited with 1: Expected 2 but got 1" },
            new AgenticPatchOptions { MaxTokens = 10_000, MaxToolRounds = 12, MaxCheckRuns = 10 },
            delivery);

        Assert.NotNull(result.Validation);
        Assert.True(
            result.Validation.Outcome == SdkPatchValidationOutcome.ReviewReady,
            $"Expected ReviewReady but got {result.Validation.Outcome}: {result.Validation.Reason} | Checks: {string.Join("; ", result.Validation.Checks.Select(c => $"{c.Phase}/{c.Name}=exit:{c.ExitCode},timeout:{c.TimedOut}"))}");
        Assert.True(result.Validation.ImprovementObserved);
        Assert.Equal(4, result.Validation.Checks.Count);
        Assert.Equal("Return Helper.Expected (2) from Value.Compute().", result.Hypothesis);
        Assert.Equal(["regression"], result.EvidenceIds);
        Assert.Equal(6, result.ModelRequests);
        Assert.Equal(6, result.CheckRuns);
        Assert.Equal(600, result.Usage.Tokens);
        Assert.Equal(new Uri("https://example.invalid/pr/42"), result.PullRequest);
        Assert.Equal(1, delivery.Calls);
        Assert.Contains(result.Steps, s => s.ToolId == "submit_patch" && !s.Succeeded && s.Summary.Contains("unverified", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Steps, s => s.ToolId == "submit_patch" && s.Succeeded);
        Assert.True(File.Exists(Path.Combine(result.GenerationDirectory, "agent-trace.json")));
        Assert.True(File.Exists(Path.Combine(result.GenerationDirectory, "result.json")));
        Assert.True(File.Exists(Path.Combine(result.Validation.Directory, "generation.json")));
        Assert.False(Directory.Exists(Path.Combine(result.GenerationDirectory, "work")));

        // Original repo must remain completely untouched.
        Assert.Equal("// dirty uncommitted local work\n", await File.ReadAllTextAsync(Path.Combine(Source, "Value.cs")));
        Assert.Equal(dirtyStatus, (await Git(Source, "status", "--porcelain")).Text);
        Assert.Equal(commit, (await Git(Source, "rev-parse", "HEAD")).Text.Trim());
    }

    [Fact]
    public async Task Stale_check_after_subsequent_edit_is_rejected_until_reverified()
    {
        var commit = await SetupFastFixtureAsync();
        var client = new ScriptedToolClient(
        [
            [
                Call("c1", "edit_file", new { path = "target.txt", before = "status=broken", after = "status=fixed" }),
                Call("c2", "run_check", new { name = "verify" })
            ],
            // Mutate file after verify passed, then try to submit without re-running verify
            [
                Call("c3", "edit_file", new { path = "target.txt", before = "status=fixed", after = "status=fixed\n# note" }),
                Call("c4", "submit_patch", new { hypothesis = "Stale check", evidenceIds = new[] { "verify" } })
            ],
            // Re-run verify on current diff and submit
            [
                Call("c5", "run_check", new { name = "verify" }),
                Call("c6", "submit_patch", new { hypothesis = "Re-verified after comment edit", evidenceIds = new[] { "verify" } })
            ]
        ]);

        var validator = new SdkPatchValidator(Path.Combine(_root, "validation"));
        var campaign = new AgenticPatchCampaign(client, validator, Meter);
        var result = await campaign.RunAsync(FastPlan(commit), new Dictionary<string, string> { ["verify"] = "status was broken" });

        Assert.NotNull(result.Validation);
        Assert.True(
            result.Validation.Outcome == SdkPatchValidationOutcome.ReviewReady,
            $"Expected ReviewReady but got {result.Validation.Outcome}: {result.Validation.Reason} | Checks: {string.Join("; ", result.Validation.Checks.Select(c => $"{c.Phase}/{c.Name}=exit:{c.ExitCode},timeout:{c.TimedOut}"))}");
        var submits = result.Steps.Where(s => s.ToolId == "submit_patch").ToArray();
        Assert.Equal(2, submits.Length);
        Assert.False(submits[0].Succeeded);
        Assert.True(submits[1].Succeeded);
    }

    [Fact]
    public async Task Security_guards_block_unallowlisted_edits_traversal_unknown_checks_and_redact_secrets()
    {
        var commit = await SetupFastFixtureAsync();
        var client = new ScriptedToolClient(
        [
            [
                Call("c1", "read_file", new { path = "../outside.txt" }),
                Call("c2", "edit_file", new { path = "readonly.txt", before = "expected=fixed", after = "expected=hacked" }),
                Call("c3", "edit_file", new { path = "target.txt", before = "status=broken", after = "status=wrong" }),
                Call("c4", "revert_file", new { path = "target.txt" }),
                Call("c5", "edit_file", new { path = "target.txt", before = "status=broken", after = "status=fixed" }),
                Call("c6", "run_check", new { name = "verify" }),
                Call("c7", "submit_patch", new { hypothesis = "Recovered via revert_file and applied minimal fix", evidenceIds = new[] { "verify" } })
            ]
        ]);

        var validator = new SdkPatchValidator(Path.Combine(_root, "validation"));
        var campaign = new AgenticPatchCampaign(client, validator, Meter);
        var secret = "sk-1234567890abcdefghijklmnop";
        var result = await campaign.RunAsync(FastPlan(commit),
            new Dictionary<string, string> { ["verify"] = $"Failed with token {secret} in log" });

        Assert.NotNull(result.Validation);
        Assert.True(
            result.Validation.Outcome == SdkPatchValidationOutcome.ReviewReady,
            $"Expected ReviewReady but got {result.Validation.Outcome}: {result.Validation.Reason} | Checks: {string.Join("; ", result.Validation.Checks.Select(c => $"{c.Phase}/{c.Name}=exit:{c.ExitCode},timeout:{c.TimedOut}"))}");
        Assert.DoesNotContain(secret, string.Join("\n", client.ObservedUserPrompts));
        Assert.Contains(result.Steps, s => s.ToolId == "read_file" && !s.Succeeded);
        Assert.Contains(result.Steps, s => s.ToolId == "edit_file" && !s.Succeeded && s.Summary.Contains("denied", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Steps, s => s.ToolId == "revert_file" && s.Succeeded);
        Assert.Equal("expected=fixed\n", await File.ReadAllTextAsync(Path.Combine(Source, "readonly.txt")));
    }

    [Fact]
    public async Task Token_and_check_budgets_abort_cleanly_without_invoking_delivery()
    {
        var commit = await SetupFastFixtureAsync();
        var client = new ScriptedToolClient(
        [
            [
                Call("c1", "run_check", new { name = "verify" }),
                Call("c2", "run_check", new { name = "verify" })
            ],
            [
                Call("c3", "edit_file", new { path = "target.txt", before = "status=broken", after = "status=fixed" })
            ]
        ], tokensPerCall: 150);

        var delivery = new RecordingDelivery();
        var validator = new SdkPatchValidator(Path.Combine(_root, "validation"));
        var campaign = new AgenticPatchCampaign(client, validator, Meter);
        var result = await campaign.RunAsync(
            FastPlan(commit),
            new Dictionary<string, string> { ["verify"] = "broken" },
            new AgenticPatchOptions { MaxTokens = 100, MaxCheckRuns = 1 },
            delivery);

        Assert.Null(result.Validation);
        Assert.Null(result.PullRequest);
        Assert.Equal(0, delivery.Calls);
        Assert.Contains("budget", result.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(result.GenerationDirectory, "result.json")));
    }

    [Fact]
    public async Task Missing_usage_fails_loudly_without_fabricating_zero()
    {
        var commit = await SetupFastFixtureAsync();
        var client = new ScriptedToolClient([[Call("c1", "list_files", new { })]], emitUsage: false);
        var validator = new SdkPatchValidator(Path.Combine(_root, "validation"));
        var campaign = new AgenticPatchCampaign(client, validator, Meter);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            campaign.RunAsync(FastPlan(commit), new Dictionary<string, string> { ["verify"] = "broken" }));
    }

    [Fact]
    public async Task Crlf_working_tree_accepts_lf_edit_anchors_and_keeps_crlf()
    {
        Directory.CreateDirectory(Source);
        await File.WriteAllBytesAsync(Path.Combine(Source, "target.txt"), "status=broken\r\nnote=keep\r\n"u8.ToArray());
        await File.WriteAllTextAsync(Path.Combine(Source, ".gitignore"), "bin/\nobj/\n");
        foreach (var args in new[]
        {
            new[] { "init", "-q" },
            ["config", "user.email", "fixture@example.invalid"],
            ["config", "user.name", "Fixture"],
            ["-c", "core.autocrlf=false", "add", "."],
            ["-c", "core.autocrlf=false", "-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "commit", "-qm", "crlf fixture"]
        })
            Assert.Equal(0, (await Git(Source, args)).Code);
        var commit = (await Git(Source, "rev-parse", "HEAD")).Text.Trim();
        Assert.Equal("i/crlf", (await Git(Source, "-c", "core.autocrlf=false", "ls-files", "--eol", "--", "target.txt")).Text.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0]);

        var client = new ScriptedToolClient(
        [
            [
                Call("c1", "read_file", new { path = "target.txt", startLine = 1, endLine = 2 }),
                Call("c2", "edit_file", new { path = "target.txt", before = "status=broken\nnote=keep", after = "status=fixed\nnote=keep" }),
                Call("c3", "run_check", new { name = "verify" }),
                Call("c4", "submit_patch", new { hypothesis = "Mark the CRLF fixture fixed.", evidenceIds = new[] { "verify" } })
            ]
        ]);
        var plan = new SdkPatchValidationPlan(Source, commit, ["target.txt"], [
            new("verify", "git", ["grep", "-F", "-q", "status=fixed", "--", "target.txt"], BaselineExpectedExitCode: 1)
        ]);
        var validator = new SdkPatchValidator(Path.Combine(_root, "validation"));
        var campaign = new AgenticPatchCampaign(client, validator, Meter);
        var result = await campaign.RunAsync(plan, new Dictionary<string, string> { ["verify"] = "status was broken" });

        Assert.NotNull(result.Validation);
        Assert.True(
            result.Validation!.Outcome == SdkPatchValidationOutcome.ReviewReady,
            $"Expected ReviewReady but got {result.Validation.Outcome}: {result.Validation.Reason} | Checks: {string.Join("; ", result.Validation.Checks.Select(c => $"{c.Phase}/{c.Name}=exit:{c.ExitCode},timeout:{c.TimedOut}"))}");
        Assert.Contains(result.Steps, s => s.ToolId == "edit_file" && s.Succeeded);
        var patched = await File.ReadAllBytesAsync(Path.Combine(result.Validation.Directory, "candidate", "target.txt"));
        Assert.Equal("status=fixed\r\nnote=keep\r\n"u8.ToArray(), patched);
    }

    private static FunctionCallContent Call(string id, string name, object args)
    {
        var dict = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args))!;
        return new FunctionCallContent(id, name, dict);
    }

    public void Dispose() => OwnedTestDirectory.Delete(_root);

    private sealed class RecordingDelivery : ISdkPatchDelivery
    {
        public int Calls { get; private set; }
        public Task<Uri> DeliverAsync(SdkPatchValidationResult validation, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new Uri("https://example.invalid/pr/42"));
        }
    }

    private sealed class ScriptedToolClient(
        IReadOnlyList<FunctionCallContent[]> turns,
        long tokensPerCall = 100,
        bool emitUsage = true) : IChatClient
    {
        private int _index;
        public List<string> ObservedUserPrompts { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            foreach (var msg in messages.Where(m => m.Role == ChatRole.User))
                ObservedUserPrompts.Add(msg.Text ?? "");
            var step = _index++;
            if (step < turns.Count)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [..turns[step]])
                {
                    FinishReason = ChatFinishReason.ToolCalls
                };
            }
            else
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, "Finished without further tool calls.")
                {
                    FinishReason = ChatFinishReason.Stop
                };
            }
            if (emitUsage)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant,
                [
                    new UsageContent(new UsageDetails { InputTokenCount = tokensPerCall / 2, OutputTokenCount = tokensPerCall - tokensPerCall / 2, TotalTokenCount = tokensPerCall })
                ]);
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
