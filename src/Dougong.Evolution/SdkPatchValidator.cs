using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dougong.Evolution;

public sealed record SdkRepositoryCheck(string Name, string Executable, IReadOnlyList<string> Arguments,
    int BaselineExpectedExitCode = 0, int CandidateExpectedExitCode = 0, int TimeoutSeconds = 60);
public sealed record SdkPatchValidationPlan(string Repository, string BaseCommit, IReadOnlyList<string> AllowedFiles,
    IReadOnlyList<SdkRepositoryCheck> Checks)
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(10);
    public bool RequireObservedImprovement { get; init; } = true;
}
public enum SdkPatchValidationOutcome { ReviewReady, NoImprovement, Rejected, Incomplete, Cancelled, Failed }
public sealed record SdkRepositoryCheckResult(string Name, string Phase, int ExitCode, bool TimedOut, string LogPath, decimal ElapsedSeconds);
public sealed record SdkPatchValidationResult(string Id, SdkPatchValidationOutcome Outcome, string BaseCommit, string PatchHash,
    string Directory, IReadOnlyList<SdkRepositoryCheckResult> Checks, bool ImprovementObserved, bool RequiresCodeReview, string Reason);

/// <summary>
/// Validates a host-requested source patch in two fresh local Git clones at a pinned commit.
/// Check executables/arguments are host-owned, never model-generated. Original working files are untouched.
/// This is directory/process isolation, not an OS sandbox; hosts choose a trusted test environment or VM.
/// </summary>
public sealed class SdkPatchValidator
{
    private readonly string _root;
    public SdkPatchValidator(string root) { ArgumentException.ThrowIfNullOrWhiteSpace(root); _root = Path.GetFullPath(root); Directory.CreateDirectory(_root); }
    internal string CreateGenerationDirectory() =>
        Directory.CreateDirectory(Path.Combine(_root, "generation-" + Guid.NewGuid().ToString("N"))).FullName;

    public async Task<SdkPatchSource> CaptureSourceAsync(string repository, string baseCommit, IReadOnlyList<string> paths, CancellationToken ct = default)
    {
        SdkPatchRules.Commit(baseCommit); ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count is < 1 or > 16) throw new ArgumentException("Require 1..16 source files.");
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            SdkPatchRules.Path(path);
            var content = await Command(repository, "git", ["show", baseCommit + ":" + path], 30, ct);
            if (content.ExitCode != 0 || content.Truncated) throw new InvalidDataException("Pinned source file unavailable or too large.");
            files.Add(path, content.Output);
        }
        return new(baseCommit, files);
    }
    public async Task<SdkPatchValidationResult> ValidateAsync(SdkPatchValidationPlan plan, string patch, CancellationToken cancellationToken = default)
    {
        plan = Freeze(plan); ValidatePatchText(patch);
        var id = Guid.NewGuid().ToString("N"); var directory = Path.Combine(_root, id); Directory.CreateDirectory(directory);
        var patchFile = Path.Combine(directory, "candidate.diff");
        await File.WriteAllTextAsync(patchFile, patch, new UTF8Encoding(false), cancellationToken);
        var patchHash = HarnessFiles.Hash(Encoding.UTF8.GetBytes(patch));
        var checks = new List<SdkRepositoryCheckResult>(); bool improved = false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); deadline.CancelAfter(plan.Timeout); var ct = deadline.Token;
        await HarnessFiles.Publish(Path.Combine(directory, "plan.json"), new { plan, patchHash, isolation = "two-new-clones; no original writes; no automatic application/commit/push" }, ct);
        async Task<SdkPatchValidationResult> Finish(SdkPatchValidationOutcome outcome, string reason)
        {
            var result = new SdkPatchValidationResult(id, outcome, plan.BaseCommit, patchHash, directory, checks.AsReadOnly(), improved, true, reason);
            await HarnessFiles.Publish(Path.Combine(directory, "result.json"), result, CancellationToken.None);
            var report = $"# SDK patch review\n\nStatus: {outcome}\nBase: {plan.BaseCommit}\nPatch SHA-256: {patchHash}\n\n{reason}\n\nRepository checks: {checks.Count}; observed regression fix: {improved}.\n\nReview candidate.diff, plan.json and all check logs. This is not approval; original repository files and branches were not changed.\n";
            await File.WriteAllTextAsync(Path.Combine(directory, "review.md"), report, CancellationToken.None);
            return result;
        }
        async Task<bool> Clone(string name)
        {
            var path = Path.Combine(directory, name);
            var cloned = await Command(directory, "git", ["clone", "--no-hardlinks", "--no-checkout", "--quiet", "--", plan.Repository, path], 60, ct);
            if (cloned.ExitCode != 0) return false;
            var checkout = await Command(path, "git", ["-c", "core.hooksPath=/dev/null", "checkout", "--quiet", "--detach", plan.BaseCommit], 60, ct);
            return checkout.ExitCode == 0;
        }
        async Task<bool> RunChecks(string name)
        {
            foreach (var check in plan.Checks)
            {
                var run = await Command(Path.Combine(directory, name), check.Executable, check.Arguments, check.TimeoutSeconds, ct);
                var log = Path.Combine(directory, name + "-" + check.Name + ".json");
                await HarnessFiles.Publish(log, run, CancellationToken.None);
                checks.Add(new(check.Name, name, run.ExitCode, run.TimedOut, log, run.Seconds));
                if (run.TimedOut || run.ExitCode != (name == "baseline" ? check.BaselineExpectedExitCode : check.CandidateExpectedExitCode)) return false;
            }
            return true;
        }
        try
        {
            var rootCheck = await Command(plan.Repository, "git", ["rev-parse", "--show-prefix"], 30, ct);
            var commitCheck = await Command(plan.Repository, "git", ["rev-parse", "--verify", plan.BaseCommit + "^{commit}"], 30, ct);
            if (rootCheck.ExitCode != 0 || rootCheck.Output.Trim().Length != 0 || commitCheck.ExitCode != 0 || commitCheck.Output.Trim() != plan.BaseCommit)
                return await Finish(SdkPatchValidationOutcome.Rejected, "Use the exact local repository root and a full pinned commit.");
            if (!await Clone("baseline")) return await Finish(SdkPatchValidationOutcome.Incomplete, "Could not create the pinned baseline clone.");
            if (!await RunChecks("baseline")) return await Finish(SdkPatchValidationOutcome.Incomplete, "Baseline did not match predeclared check outcomes; no candidate score.");
            if ((await Command(Path.Combine(directory, "baseline"), "git", ["rev-parse", "HEAD"], 30, ct)).Output.Trim() != plan.BaseCommit
                || (await Command(Path.Combine(directory, "baseline"), "git", ["diff", "--exit-code", "HEAD", "--"], 30, ct)).ExitCode != 0)
                return await Finish(SdkPatchValidationOutcome.Incomplete, "Baseline checks modified tracked source.");
            if (!await Clone("candidate")) return await Finish(SdkPatchValidationOutcome.Incomplete, "Could not create the candidate clone.");
            var work = Path.Combine(directory, "candidate");
            var stat = await Command(work, "git", ["apply", "--numstat", "--", patchFile], 30, ct);
            if (stat.ExitCode != 0 || stat.Truncated) return await Finish(SdkPatchValidationOutcome.Rejected, "Patch has no valid bounded textual diff.");
            var changed = new List<string>();
            foreach (var line in stat.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var fields = line.Split('\t');
                if (fields.Length != 3 || !long.TryParse(fields[0], out _) || !long.TryParse(fields[1], out _)) return await Finish(SdkPatchValidationOutcome.Rejected, "Binary, rename or ambiguous paths are unsupported.");
                var path = fields[2]; SdkPatchRules.Path(path);
                if (!plan.AllowedFiles.Contains(path, StringComparer.Ordinal)) return await Finish(SdkPatchValidationOutcome.Rejected, "Patch touches a file outside the host allowlist.");
                for (var probe = Path.Combine(work, path); probe.Length > work.Length; probe = Path.GetDirectoryName(probe)!)
                    if (File.Exists(probe) && new FileInfo(probe).LinkTarget is not null || Directory.Exists(probe) && new DirectoryInfo(probe).LinkTarget is not null)
                        return await Finish(SdkPatchValidationOutcome.Rejected, "Patch paths must not traverse tracked symlinks.");
                changed.Add(path);
            }
            if (changed.Count == 0 || changed.Count > 16) return await Finish(SdkPatchValidationOutcome.Rejected, "No bounded source changes.");
            var verify = await Command(work, "git", ["apply", "--check", "--index", "--whitespace=error", "--", patchFile], 30, ct);
            if (verify.ExitCode != 0) return await Finish(SdkPatchValidationOutcome.Rejected, "Patch does not apply cleanly to the pinned revision.");
            if ((await Command(work, "git", ["apply", "--index", "--whitespace=error", "--", patchFile], 30, ct)).ExitCode != 0)
                return await Finish(SdkPatchValidationOutcome.Rejected, "Patch application failed in the candidate clone.");
            var expectedDiff = await Command(work, "git", ["diff", "--cached", "--binary", "HEAD", "--"], 30, ct);
            if (expectedDiff.Truncated || string.IsNullOrWhiteSpace(expectedDiff.Output)) return await Finish(SdkPatchValidationOutcome.Rejected, "No reviewable source diff.");
            if (!await RunChecks("candidate")) return await Finish(SdkPatchValidationOutcome.Rejected, "Candidate check failed/timed out; no patch approved.");
            var actualDiff = await Command(work, "git", ["diff", "--cached", "--binary", "HEAD", "--"], 30, ct);
            if (actualDiff.Truncated || actualDiff.Output != expectedDiff.Output
                || (await Command(work, "git", ["rev-parse", "HEAD"], 30, ct)).Output.Trim() != plan.BaseCommit
                || (await Command(work, "git", ["diff", "--exit-code", "--"], 30, ct)).ExitCode != 0)
                return await Finish(SdkPatchValidationOutcome.Rejected, "Checks modified the candidate source/index.");
            improved = plan.Checks.Any(c => c.BaselineExpectedExitCode != c.CandidateExpectedExitCode && c.CandidateExpectedExitCode == 0);
            if (plan.RequireObservedImprovement && !improved) return await Finish(SdkPatchValidationOutcome.NoImprovement, "Checks passed but no predeclared failing regression became passing.");
            return await Finish(SdkPatchValidationOutcome.ReviewReady, "Pinned baseline and candidate checks matched; review the patch before any original-repository change.");
        }
        catch (OperationCanceledException) { return await Finish(SdkPatchValidationOutcome.Cancelled, "Cancelled; original repository untouched."); }
        catch (Exception ex) when (ex is not IOException and not UnauthorizedAccessException)
        { return await Finish(SdkPatchValidationOutcome.Failed, "Validation failed: " + ex.GetType().Name); }
    }
    private static SdkPatchValidationPlan Freeze(SdkPatchValidationPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan); SdkPatchRules.Commit(plan.BaseCommit); ArgumentException.ThrowIfNullOrWhiteSpace(plan.Repository);
        ArgumentNullException.ThrowIfNull(plan.AllowedFiles); ArgumentNullException.ThrowIfNull(plan.Checks);
        if (plan.AllowedFiles.Count is < 1 or > 16 || plan.Checks.Count is < 1 or > 16 || plan.Timeout <= TimeSpan.Zero || plan.Timeout > TimeSpan.FromMinutes(30)) throw new ArgumentException("Invalid SDK validation plan.");
        foreach (var path in plan.AllowedFiles) SdkPatchRules.Path(path);
        var checks = plan.Checks.Select(c => c with { Arguments = Array.AsReadOnly(c.Arguments.ToArray()) }).ToArray();
        if (checks.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count() != checks.Length || checks.Any(c => c is null || !Regex.IsMatch(c.Name, "\\A[a-z0-9-]{1,64}\\z")
            || string.IsNullOrWhiteSpace(c.Executable) || c.Executable.Length > 1024 || c.Arguments.Count > 64 || c.Arguments.Any(a => a is null || a.Length > 4096)
            || c.TimeoutSeconds is < 1 or > 120 || c.BaselineExpectedExitCode is < 0 or > 255 || c.CandidateExpectedExitCode != 0)) throw new ArgumentException("Checks must be bounded host-owned commands; candidate checks must pass.");
        return plan with { Repository = Path.GetFullPath(plan.Repository), BaseCommit = plan.BaseCommit.ToLowerInvariant(), AllowedFiles = Array.AsReadOnly(plan.AllowedFiles.ToArray()), Checks = Array.AsReadOnly(checks) };
    }
    private static void ValidatePatchText(string patch)
    {
        if (string.IsNullOrWhiteSpace(patch) || Encoding.UTF8.GetByteCount(patch) > 262144 || patch.Contains('\0')
            || Regex.IsMatch(patch, "^(?:rename from |rename to |copy from |copy to )", RegexOptions.Multiline | RegexOptions.CultureInvariant)
            || patch.Contains("GIT binary patch", StringComparison.Ordinal) || patch.Contains(" 120000", StringComparison.Ordinal) || patch.Contains(" 160000", StringComparison.Ordinal))
            throw new InvalidDataException("Require a bounded text patch without symlink/submodule modes.");
    }
    private sealed record ProcessOutput(int ExitCode, bool TimedOut, string Output, bool Truncated, decimal Seconds);
    private static async Task<ProcessOutput> Command(string directory, string executable, IReadOnlyList<string> arguments, int seconds, CancellationToken ct)
    {
        var start = new ProcessStartInfo(executable) { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        foreach (var key in start.Environment.Keys.ToArray())
            if (new[] { "KEY", "TOKEN", "SECRET", "PASSWORD" }.Any(s => key.Contains(s, StringComparison.OrdinalIgnoreCase))) start.Environment.Remove(key);
        start.Environment["GIT_TERMINAL_PROMPT"] = "0"; start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        var clock = Stopwatch.StartNew(); using var process = Process.Start(start) ?? throw new IOException("Cannot start host repository check.");
        async Task<(string Text, bool Truncated)> Read(StreamReader reader)
        {
            var result = new StringBuilder(); var buffer = new char[4096]; int count; bool truncated = false;
            while ((count = await reader.ReadAsync(buffer)) > 0)
            { var keep = Math.Min(count, Math.Max(0, 65536 - result.Length)); result.Append(buffer, 0, keep); truncated |= keep < count; }
            return (result.ToString(), truncated);
        }
        var stdout = Read(process.StandardOutput); var stderr = Read(process.StandardError);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct); stop.CancelAfter(TimeSpan.FromSeconds(seconds)); bool timeout = false;
        try { await process.WaitForExitAsync(stop.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(true); await process.WaitForExitAsync(CancellationToken.None);
            await Task.WhenAll(stdout, stderr); ct.ThrowIfCancellationRequested(); timeout = true;
        }
        var a = await stdout; var b = await stderr;
        return new(timeout ? -1 : process.ExitCode, timeout, a.Text + b.Text, a.Truncated || b.Truncated, (decimal)clock.Elapsed.TotalSeconds);
    }
}
internal static class SdkPatchRules
{
    internal static void Commit(string value)
    { if (value is null || value.Length != 40 || value.Any(c => !char.IsAsciiHexDigit(c))) throw new ArgumentException("Use a full pinned Git commit."); }
    internal static void Path(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 256 || !Regex.IsMatch(value, "\\A[a-zA-Z0-9_./-]+\\z") || value.StartsWith('/')
            || value.Split('/').Any(p => p.Length == 0 || p is "." or ".." or ".git" or ".gitmodules")) throw new ArgumentException("Require an allowlisted relative source path.");
    }
}
