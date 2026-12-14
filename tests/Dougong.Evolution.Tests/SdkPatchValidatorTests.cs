using System.Diagnostics;
using Dougong.Evolution;

namespace Dougong.Evolution.Tests;
public sealed class SdkPatchValidatorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sdk-patch-tests-" + Guid.NewGuid().ToString("N"));
    private string Source => Path.Combine(_root, "source");
    private const string Old = "internal static class Value { internal const int Answer = 1; }\n";
    internal const string Patch = "diff --git a/Value.cs b/Value.cs\n--- a/Value.cs\n+++ b/Value.cs\n@@ -1 +1 @@\n-internal static class Value { internal const int Answer = 1; }\n+internal static class Value { internal const int Answer = 2; }\n";
    private static async Task<(int Code, string Text)> Run(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(); return (process.ExitCode, await stdout + await stderr);
    }
    private async Task<string> Setup()
    {
        Directory.CreateDirectory(Source);
        await File.WriteAllTextAsync(Path.Combine(Source, "Value.cs"), Old);
        await File.WriteAllTextAsync(Path.Combine(Source, "Program.cs"), "if (args.Length > 0) await Task.Delay(10000); return Value.Answer == 2 ? 0 : 1;\n");
        await File.WriteAllTextAsync(Path.Combine(Source, ".gitignore"), "bin/\nobj/\n");
        await File.WriteAllTextAsync(Path.Combine(Source, "Fixture.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings><IsPackable>false</IsPackable><NuGetAudit>false</NuGetAudit></PropertyGroup></Project>");
        foreach (var args in new[] { new[] { "init", "-q" }, ["config", "user.email", "fixture@example.invalid"], ["config", "user.name", "Fixture"], ["add", "."], ["-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "commit", "-qm", "fixture"] })
            Assert.Equal(0, (await Run(Source, args)).Code);
        return (await Run(Source, "rev-parse", "HEAD")).Text.Trim();
    }
    private SdkPatchValidationPlan FullPlan(string commit) => new(Source, commit, ["Value.cs"], [
        new("build", "dotnet", ["build", "Fixture.csproj", "--nologo", "-v", "quiet"]),
        new("regression", "dotnet", ["run", "--project", "Fixture.csproj", "--no-build"], BaselineExpectedExitCode: 1),
    ]);
    private SdkPatchValidationPlan FastPlan(string commit) => new(Source, commit, ["Value.cs"], [new("head", "git", ["rev-parse", "--verify", "HEAD"])]) { RequireObservedImprovement = false };
    [Fact]
    public async Task Pinned_clones_fix_a_real_executable_regression_and_leave_dirty_original_untouched()
    {
        var commit = await Setup();
        await File.WriteAllTextAsync(Path.Combine(Source, "Value.cs"), "uncommitted local work\n");
        var before = (await Run(Source, "status", "--porcelain")).Text;
        var validator = new SdkPatchValidator(Path.Combine(_root, "validation"));
        var captured = await validator.CaptureSourceAsync(Source, commit, ["Value.cs"]);
        Assert.Equal(Old, captured.Files["Value.cs"]);
        var result = await validator.ValidateAsync(FullPlan(commit), Patch);
        Assert.Equal(SdkPatchValidationOutcome.ReviewReady, result.Outcome);
        Assert.True(result.ImprovementObserved); Assert.True(result.RequiresCodeReview); Assert.Equal(4, result.Checks.Count);
        Assert.Equal("uncommitted local work\n", await File.ReadAllTextAsync(Path.Combine(Source, "Value.cs")));
        Assert.Equal(before, (await Run(Source, "status", "--porcelain")).Text);
        Assert.Equal(commit, (await Run(Source, "rev-parse", "HEAD")).Text.Trim());
        Assert.True(File.Exists(Path.Combine(result.Directory, "review.md")));
    }
    [Fact]
    public async Task A_patch_outside_the_allowlist_is_rejected_without_source_writes()
    {
        var commit = await Setup();
        var r = await new SdkPatchValidator(Path.Combine(_root, "validation")).ValidateAsync(FastPlan(commit) with { AllowedFiles = ["Program.cs"] }, Patch);
        Assert.Equal(SdkPatchValidationOutcome.Rejected, r.Outcome); Assert.Equal(Old, await File.ReadAllTextAsync(Path.Combine(Source, "Value.cs")));
    }
    [Fact]
    public async Task A_stale_patch_cannot_be_scored()
    {
        var commit = await Setup();
        var r = await new SdkPatchValidator(Path.Combine(_root, "validation")).ValidateAsync(FastPlan(commit), Patch.Replace("Answer = 1", "Answer = 99"));
        Assert.Equal(SdkPatchValidationOutcome.Rejected, r.Outcome);
    }
    [Fact]
    public async Task Passing_checks_without_an_observed_regression_fix_are_not_called_improvement()
    {
        var commit = await Setup();
        var r = await new SdkPatchValidator(Path.Combine(_root, "validation")).ValidateAsync(FastPlan(commit) with { RequireObservedImprovement = true }, Patch);
        Assert.Equal(SdkPatchValidationOutcome.NoImprovement, r.Outcome); Assert.False(r.ImprovementObserved);
    }
    [Fact]
    public async Task Unexpected_baseline_failure_stops_before_candidate_execution()
    {
        var commit = await Setup(); var plan = FullPlan(commit);
        plan = plan with { Checks = plan.Checks.Select(c => c with { BaselineExpectedExitCode = 0 }).ToArray() };
        var r = await new SdkPatchValidator(Path.Combine(_root, "validation")).ValidateAsync(plan, Patch);
        Assert.Equal(SdkPatchValidationOutcome.Incomplete, r.Outcome);
        Assert.DoesNotContain(r.Checks, c => c.Phase == "candidate");
    }
    [Fact]
    public async Task Host_check_timeout_is_killed_and_never_accepted()
    {
        var commit = await Setup(); var plan = FullPlan(commit);
        plan = plan with { Checks = [plan.Checks[0], new("timeout", "dotnet", ["run", "--project", "Fixture.csproj", "--no-build", "--", "wait"], TimeoutSeconds: 1)] };
        var r = await new SdkPatchValidator(Path.Combine(_root, "validation")).ValidateAsync(plan, Patch);
        Assert.Equal(SdkPatchValidationOutcome.Incomplete, r.Outcome); Assert.Contains(r.Checks, c => c.TimedOut);
    }
    [Theory]
    [InlineData("../outside")]
    [InlineData(".git/config")]
    [InlineData("/absolute")]
    public async Task Invalid_file_selectors_never_run_a_check(string path)
    {
        var commit = await Setup();
        await Assert.ThrowsAsync<ArgumentException>(() => new SdkPatchValidator(Path.Combine(_root, "validation")).ValidateAsync(FastPlan(commit) with { AllowedFiles = [path] }, Patch));
    }
    [Fact]
    public async Task Rename_metadata_cannot_hide_a_source_outside_the_allowlist()
    {
        var plan = new SdkPatchValidationPlan(Source, new string('a', 40), ["Allowed.cs"], [new("head", "git", ["rev-parse", "HEAD"])]);
        const string rename = "diff --git a/Outside.cs b/Allowed.cs\nsimilarity index 100%\nrename from Outside.cs\nrename to Allowed.cs\n";
        await Assert.ThrowsAsync<InvalidDataException>(() => new SdkPatchValidator(Path.Combine(_root, "validation")).ValidateAsync(plan, rename));
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
