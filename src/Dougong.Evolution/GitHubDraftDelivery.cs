using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Explicit host opt-in. Reapply the validated patch in a fresh clone, then open a draft via git and gh.</summary>
public sealed class GitHubDraftDelivery(string repository, string githubRepository, string baseBranch,
    string approvedBaseCommit, string approvedRemoteTip, string title, string body) : ISdkPatchDelivery
{
    public async Task<Uri> DeliverAsync(SdkPatchValidationResult validation, CancellationToken ct)
    {
        SdkPatchRules.Commit(approvedBaseCommit);
        SdkPatchRules.Commit(approvedRemoteTip);
        if (!Regex.IsMatch(githubRepository, @"\A[A-Za-z0-9_-]+/[A-Za-z0-9_.-]+\z") ||
            !Regex.IsMatch(baseBranch, @"\A[A-Za-z0-9][A-Za-z0-9_./-]*\z") ||
            validation.BaseCommit != approvedBaseCommit || validation.Outcome != SdkPatchValidationOutcome.ReviewReady ||
            !validation.ImprovementObserved || validation.Checks.Any(c => c.TimedOut))
            throw new InvalidOperationException("Unapproved repository or validation result.");
        var directory = Path.GetFullPath(validation.Directory);
        using var lease = await HarnessFiles.Lock(Path.Combine(directory, "publish.lock"), ct);
        var diff = await HarnessFiles.ReadBounded(Path.Combine(directory, "candidate.diff"), 262144, ct);
        if (HarnessFiles.Hash(diff) != validation.PatchHash) throw new InvalidDataException("Patch changed after verification.");
        using var plan = JsonDocument.Parse(await HarnessFiles.ReadBounded(Path.Combine(directory, "plan.json"), 1024 * 1024, ct));
        var checks = plan.RootElement.GetProperty("plan").Deserialize<SdkPatchValidationPlan>(HarnessBundleRules.Json)!;
        if (checks.BaseCommit != approvedBaseCommit || Path.GetFullPath(repository) != checks.Repository ||
            plan.RootElement.GetProperty("patchHash").GetString() != validation.PatchHash ||
            !checks.Checks.Any(c => c.BaselineExpectedExitCode != 0) ||
            checks.Checks.Any(c => !validation.Checks.Any(r => r.Name == c.Name && r.Phase == "baseline" && r.ExitCode == c.BaselineExpectedExitCode) ||
                !validation.Checks.Any(r => r.Name == c.Name && r.Phase == "candidate" && r.ExitCode == 0)))
            throw new InvalidDataException("Repository checks do not match the pinned campaign.");
        var remote = "https://github.com/" + githubRepository + ".git";
        var branch = "auto-harness/" + approvedBaseCommit[..10] + "-" + validation.PatchHash[..12].ToLowerInvariant();
        var checkout = Path.Combine(directory, "publish-" + Guid.NewGuid().ToString("N"));
        await Run(directory, "git", ct, "clone", "--no-hardlinks", "--no-checkout", "--quiet", "--", checks.Repository, checkout);
        try
        {
            Task<string> Git(params string[] args) => Run(checkout, "git", ct, ["-c", "core.hooksPath=/dev/null", .. args]);
            await Git("merge-base", "--is-ancestor", approvedRemoteTip, approvedBaseCommit);
            await Git("checkout", "--detach", "--quiet", approvedBaseCommit);
            var patch = Path.Combine(checkout, ".git", "approved.diff");
            await File.WriteAllBytesAsync(patch, diff, ct);
            await Git("apply", "--index", "--whitespace=error", "--", patch);
            var changed = await Git("diff", "--cached", "--name-only", "--no-renames");
            if (string.IsNullOrEmpty(changed) || changed.Split('\n').Except(checks.AllowedFiles).Any())
                throw new InvalidDataException("Delivery file set changed.");
            var tree = await Git("write-tree");
            var reference = "refs/heads/" + branch;
            var existing = await Git("ls-remote", remote, reference);
            if (existing.Length == 0)
            {
                var upstream = await Git("ls-remote", remote, "refs/heads/" + baseBranch);
                if (!upstream.StartsWith(approvedRemoteTip + "\t", StringComparison.Ordinal))
                    throw new InvalidOperationException("Remote base changed.");
                var commit = await Git("commit-tree", tree, "-p", approvedBaseCommit, "-m", title);
                await Git("push", "--porcelain", remote, commit + ":" + reference);
            }
            await Git("fetch", "--quiet", remote, reference);
            if (await Git("rev-parse", "FETCH_HEAD^{tree}") != tree ||
                await Git("show", "-s", "--format=%P", "FETCH_HEAD") != approvedBaseCommit)
                throw new InvalidDataException("Unexpected remote head.");
            var sha = await Git("rev-parse", "FETCH_HEAD");
            var url = await Run(checkout, "gh", ct, "pr", "list", "--repo", githubRepository, "--head", branch,
                "--base", baseBranch, "--state", "all", "--json", "url,headRefOid,isCrossRepository", "--jq",
                ".[] | select(.isCrossRepository == false and .headRefOid == \"" + sha + "\") | .url");
            if (string.IsNullOrEmpty(url))
            {
                var message = Path.Combine(directory, "pull-request.md");
                await File.WriteAllTextAsync(message, body + "\n\nValidated patch SHA-256 `" + validation.PatchHash + "`\n", ct);
                url = await Run(checkout, "gh", ct, "pr", "create", "--draft", "--repo", githubRepository,
                    "--base", baseBranch, "--head", branch, "--title", title, "--body-file", message);
            }
            if (!url.StartsWith(remote[..^4] + "/pull/", StringComparison.OrdinalIgnoreCase) || !int.TryParse(url.Split('/').Last(), out _))
                throw new InvalidDataException("Unexpected GitHub response.");
            await HarnessFiles.Publish(Path.Combine(directory, "pull-request.json"), new { url, sha, tree, branch, validation.PatchHash }, ct);
            return new Uri(url);
        }
        finally { OwnedDirectory.Delete(checkout); }
    }

    private static async Task<string> Run(string cwd, string command, CancellationToken ct, params string[] args)
    {
        var start = new ProcessStartInfo(command)
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (command is "git" or "git.exe")
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("core.longpaths=true");
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("core.autocrlf=false");
        }
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.Environment.Remove("DOUGONG_PROVIDER_KEY");
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GH_PROMPT_DISABLED"] = "1";
        using var process = Process.Start(start) ?? throw new IOException("Delivery command unavailable.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(true);
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }
        await Task.WhenAll(stdout, stderr);
        if (process.ExitCode != 0) throw new IOException($"{command} {args[0]} failed ({process.ExitCode}).");
        return (await stdout).Trim();
    }
}
