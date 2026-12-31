using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dougong.Evolution;

public sealed record SdkRepositoryCheck(string Name, string Executable, IReadOnlyList<string> Arguments,
    int BaselineExpectedExitCode = 0, int CandidateExpectedExitCode = 0, int TimeoutSeconds = 60)
{
    /// <summary>Declaration exercised by this host-owned NonTargetChecks entry at the pinned commit.</summary>
    public RepositoryUpstream.Site? Protects { get; init; }
}
public sealed record SdkPatchValidationPlan(string Repository, string BaseCommit, IReadOnlyList<string> AllowedFiles,
    IReadOnlyList<SdkRepositoryCheck> Checks)
{
    /// <summary>Ordered, host-owned syntax and smoke checks. All must pass before candidate grading.</summary>
    public IReadOnlyList<SdkRepositoryCheck> PreflightChecks {get;init;}=[];
    /// <summary>Optional declaration-level line spans. When set, any diff hunk outside these spans is rejected.</summary>
    public IReadOnlyList<SdkDeclarationScope> AllowedDeclarations { get; init; } = [];
    /// <summary>Independent host-owned checks verifying non-target behavior did not regress. Never counted as improvement.</summary>
    public IReadOnlyList<SdkRepositoryCheck> NonTargetChecks { get; init; } = [];
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(10);
    public bool RequireObservedImprovement { get; init; } = true;
}
public enum SdkPatchValidationOutcome { ReviewReady, NoImprovement, Rejected, Incomplete, Cancelled, Failed }
public sealed record SdkRepositoryCheckResult(string Name, string Phase, int ExitCode, bool TimedOut, string LogPath, decimal ElapsedSeconds);
public sealed record SdkPatchValidationResult(string Id, SdkPatchValidationOutcome Outcome, string BaseCommit, string PatchHash,
    string Directory, IReadOnlyList<SdkRepositoryCheckResult> Checks, bool ImprovementObserved, bool RequiresCodeReview, string Reason)
{
    /// <summary>Preservation evidence is separate from scored behavior checks.</summary>
    public IReadOnlyList<SdkRepositoryCheckResult> Protection { get; init; } = [];
}

/// <summary>
/// Validates a host-requested source patch in two fresh local Git clones at a pinned commit.
/// Check executables/arguments are host-owned, never model-generated. Original working files are untouched.
/// This is directory/process isolation, not an OS sandbox; hosts choose a trusted test environment or VM.
/// </summary>
public sealed class SdkPatchValidator
{
    private readonly string _root;
    public SdkPatchValidator(string root) { ArgumentException.ThrowIfNullOrWhiteSpace(root); _root = Path.GetFullPath(root); Directory.CreateDirectory(_root); }
    internal static async Task<string> DeclarationIndex(string repository,string commit,CancellationToken ct)
    {
        SdkPatchRules.Commit(commit);
        var result=await Command(repository,"git",["grep","-n","-I","-E","^def ",commit,"--","*.py"],30,ct,4194304);
        if(result.ExitCode!=0 || result.Truncated)throw new InvalidDataException("Incomplete pinned declaration index.");
        return result.Output;
    }

    private const int BlobLimit=131072;

    // Exclude unretrievable blobs before grep so an unrelated generated bundle
    // cannot exhaust the index budget or prevent capture of the other roots.
    private static async Task<string[]> IndexScope(string repository,string commit,CancellationToken ct)
    {
        var tree=await Command(repository,"git",["ls-tree","-r","-l","-z",commit],30,ct,16777216);
        if(tree.ExitCode!=0 || tree.Truncated)throw new InvalidDataException("Incomplete pinned tree.");
        var paths=new List<string>{"*.py","*.js"};
        foreach(var entry in tree.Output.Split('\0',StringSplitOptions.RemoveEmptyEntries))
        {
            var split=entry.IndexOf('\t');
            if(split<0)throw new InvalidDataException("Missing tree path.");
            var path=entry[(split+1)..];
            if(!path.EndsWith(".js",StringComparison.Ordinal) && !path.EndsWith(".py",StringComparison.Ordinal))continue;
            var fields=entry[..split].Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if(fields is ["100644" or "100755","blob",_,var size] && long.TryParse(size,out var bytes) &&
               (bytes<=BlobLimit || path.EndsWith(".py",StringComparison.Ordinal)))continue;
            paths.Add(":(exclude,literal)"+path);
        }
        if(paths.Sum(s=>Encoding.UTF8.GetByteCount(s)+1)>65536)
            throw new InvalidDataException("Too many exclusions for bounded repository search.");
        return paths.ToArray();
    }

    internal static async Task<string> SymptomIndex(string repository,string commit,CancellationToken ct,bool deep=false)
    {
        SdkPatchRules.Commit(commit);
        var paths=await IndexScope(repository,commit,ct);
        var result=await Command(repository,"git",["grep","-n","-I","-B","48","-A",deep?"400":"64","-E","^(export )?(default )?(async )?(def|function|const|var|let|class) ",commit,"--",..paths],30,ct,33554432);
        if(result.ExitCode!=0 || result.Truncated)throw new InvalidDataException("Incomplete symptom index.");
        return result.Output;
    }

    internal static async Task<string> ProductionIndex(string repository,string commit,CancellationToken ct)
    {
        SdkPatchRules.Commit(commit);
        var result=await Command(repository,"git",["grep","-n","-I","-E","^(export )?(default )?(async )?(def|function|const|var|let|class) ",commit,"--","*.py","*.js"],30,ct,4194304);
        if(result.ExitCode!=0 || result.Truncated)throw new InvalidDataException("Incomplete source index.");
        return result.Output;
    }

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
            // Source blobs are host input, separate from the 64 KiB diagnostic log.
            var content = await Command(repository, "git", ["show", baseCommit + ":" + path], 30, ct, BlobLimit);
            if (content.ExitCode != 0 || content.Truncated) throw new InvalidDataException("Pinned source file unavailable or too large.");
            files.Add(path, content.Output);
        }
        return new(baseCommit, files);
    }
    // The public full-blob API remains strict. For large Python modules retrieve only
    // indexed definitions, preserving physical coordinates and bounded hunk context.
    internal async Task<SdkPatchSource> CaptureSitesAsync(string repo,string commit,RepositoryUpstream.Site[] sites,CancellationToken ct)
    {
        var paths=sites.Select(s=>s.Path).Distinct().ToArray();
        if(paths.Length is <1 or >16)throw new InvalidDataException("Invalid site count.");
        var files=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var path in paths)
        {
            try { files[path]=(await CaptureSourceAsync(repo,commit,[path],ct)).Files[path]; }
            catch(InvalidDataException) when(path.EndsWith(".py",StringComparison.Ordinal))
            {
                var selected=sites.Where(s=>s.Path==path).ToArray();
                if(selected.Any(s=>!Regex.IsMatch(s.Name,@"^\w+$")))throw;
                var pattern="^(async )?(def|class) ("+string.Join("|",selected.Select(s=>s.Name))+")([^[:alnum:]_]|$)";
                var result=await Command(repo,"git",["grep","-h","-n","-I","-B","5","-A","308","-E",pattern,commit,"--",path],30,ct,131072);
                if(result.ExitCode!=0 || result.Truncated)throw;
                var text=new StringBuilder();
                int position=0;
                foreach(var row in result.Output.Split('\n'))
                {
                    if(row is "" or "--")continue;
                    int i=row.IndexOfAny([':', '-']);
                    if(i<1 || !int.TryParse(row[..i],out int line) || line<=position || line>131072)throw;
                    text.Append('\n',line-position-1).Append(row.AsSpan(i+1)).Append('\n');
                    if(text.Length>131072)throw;
                    position=line;
                }
                files[path]=text.ToString();
            }
        }
        return new(commit,files);
    }

    public async Task<SdkPatchValidationResult> ValidateAsync(SdkPatchValidationPlan plan, string patch, CancellationToken cancellationToken = default)
    {
        plan = Freeze(plan); ValidatePatchText(patch);
        var id = Guid.NewGuid().ToString("N"); var directory = Path.Combine(_root, id); Directory.CreateDirectory(directory);
        var patchFile = Path.Combine(directory, "candidate.diff");
        await File.WriteAllTextAsync(patchFile, patch, new UTF8Encoding(false), cancellationToken);
        var patchHash = HarnessFiles.Hash(Encoding.UTF8.GetBytes(patch));
        var protection = new List<SdkRepositoryCheckResult>();
        var checks = new List<SdkRepositoryCheckResult>(); bool improved = false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); deadline.CancelAfter(plan.Timeout); var ct = deadline.Token;
        await HarnessFiles.Publish(Path.Combine(directory, "plan.json"), new { plan, patchHash, isolation = "two-new-clones; no original writes; no automatic application/commit/push" }, ct);
        async Task<SdkPatchValidationResult> Finish(SdkPatchValidationOutcome outcome, string reason)
        {
            var result = new SdkPatchValidationResult(id, outcome, plan.BaseCommit, patchHash, directory, checks.AsReadOnly(), improved, true, reason)
                { Protection = protection.AsReadOnly() };
            await HarnessFiles.Publish(Path.Combine(directory, "result.json"), result, CancellationToken.None);
            var report = $"# SDK patch review\n\nStatus: {outcome}\nBase: {plan.BaseCommit}\nPatch SHA-256: {patchHash}\n\n{reason}\n\nRepository checks: {checks.Count}; observed regression fix: {improved}.\n\nReview candidate.diff, plan.json and all check logs. This is not approval; original repository files and branches were not changed.\n";
            await File.WriteAllTextAsync(Path.Combine(directory, "review.md"), report, CancellationToken.None);
            return result;
        }
        async Task<bool> Clone(string name) =>
            await CloneAtCommitAsync(plan.Repository, plan.BaseCommit, Path.Combine(directory, name), ct);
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
        async Task<bool> RunNonTargetChecks(string name)
        {
            var phase = name + "-nontarget";
            foreach (var check in plan.NonTargetChecks)
            {
                var run = await Command(Path.Combine(directory, name), check.Executable, check.Arguments, check.TimeoutSeconds, ct);
                var log = Path.Combine(directory, phase + "-" + check.Name + ".json");
                await HarnessFiles.Publish(log, run, CancellationToken.None);
                (check.Protects == null ? checks : protection).Add(new(check.Name, phase, run.ExitCode, run.TimedOut, log, run.Seconds));
                if (run.TimedOut || run.Truncated || run.ExitCode != 0) return false;
            }
            return true;
        }
        try
        {
            var rootCheck = await Command(plan.Repository, "git", ["rev-parse", "--show-prefix"], 30, ct);
            var commitCheck = await Command(plan.Repository, "git", ["rev-parse", "--verify", plan.BaseCommit + "^{commit}"], 30, ct);
            if (rootCheck.ExitCode != 0 || rootCheck.Output.Trim().Length != 0 || commitCheck.ExitCode != 0 || commitCheck.Output.Trim() != plan.BaseCommit)
                return await Finish(SdkPatchValidationOutcome.Rejected, "Use the exact local repository root and a full pinned commit.");
            var cloned = await Task.WhenAll(Clone("baseline"), Clone("candidate"));
            if (!cloned.All(x => x)) return await Finish(SdkPatchValidationOutcome.Incomplete, "Could not create both pinned clones.");
            // A case-folded filesystem can map two tracked names onto one file.
            // Detect aliases before running either check, even for byte-identical blobs.
            var names = await Command(Path.Combine(directory, "candidate"), "git",
                ["ls-files", "-z", "--", ..plan.AllowedFiles.Select(p => ":(icase,literal)" + p)], 30, ct);
            var tracked = names.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (names.ExitCode != 0 || names.Truncated || tracked.Distinct(StringComparer.OrdinalIgnoreCase).Count() != tracked.Length)
                return await Finish(SdkPatchValidationOutcome.Incomplete, "Ambiguous or unreadable tracked paths.");
            if (!await RunChecks("baseline")) return await Finish(SdkPatchValidationOutcome.Incomplete, "Baseline did not match predeclared check outcomes; no candidate score.");
            if (!await RunNonTargetChecks("baseline")) return await Finish(SdkPatchValidationOutcome.Incomplete, "Baseline non-target check failed; no candidate score.");
            if ((await Command(Path.Combine(directory, "baseline"), "git", ["rev-parse", "HEAD"], 30, ct)).Output.Trim() != plan.BaseCommit
                || (await Command(Path.Combine(directory, "baseline"), "git", ["diff", "--exit-code", "HEAD", "--"], 30, ct)).ExitCode != 0)
                return await Finish(SdkPatchValidationOutcome.Incomplete, "Baseline checks modified tracked source.");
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
            var verify = await Command(work, "git", ["apply", "--check", "--index", "--whitespace=nowarn", "--", patchFile], 30, ct);
            if (verify.ExitCode != 0) return await Finish(SdkPatchValidationOutcome.Rejected, "Patch does not apply cleanly to the pinned revision.");
            if ((await Command(work, "git", ["apply", "--index", "--whitespace=nowarn", "--", patchFile], 30, ct)).ExitCode != 0)
                return await Finish(SdkPatchValidationOutcome.Rejected, "Patch application failed in the candidate clone.");
            // Canonical full-file patches repeat unchanged lines. Enforce whitespace on
            // actual staged changes, including new blank lines at EOF, before running code.
            if ((await Command(work, "git", ["-c", "core.whitespace=cr-at-eol", "diff", "--cached", "--check", "HEAD", "--"], 30, ct)).ExitCode != 0)
                return await Finish(SdkPatchValidationOutcome.Rejected, "Patch introduces whitespace errors or conflict markers.");
            var expectedDiff = await Command(work, "git", ["diff", "--cached", "--binary", "HEAD", "--"], 30, ct);
            if (expectedDiff.Truncated || string.IsNullOrWhiteSpace(expectedDiff.Output)) return await Finish(SdkPatchValidationOutcome.Rejected, "No reviewable source diff.");
            if (plan.AllowedDeclarations.Count > 0)
            {
                var zeroDiff = await Command(work, "git", ["diff", "--cached", "-U0", "HEAD", "--"], 30, ct);
                if (zeroDiff.Truncated || zeroDiff.ExitCode != 0)
                    return await Finish(SdkPatchValidationOutcome.Incomplete, "Could not inspect declaration-level diff.");
                if (RepositoryEditBoundary.ValidatePatchDiff(zeroDiff.Output, plan.AllowedDeclarations) is { } boundaryError)
                    return await Finish(SdkPatchValidationOutcome.Rejected, boundaryError);
            }
            if(plan.PreflightChecks.Count>0)
            {
                // A preview must never seed the grading clone with generated files or cached results.
                var preview=Path.Combine(directory,"preflight");
                if(!await Clone("preflight") ||
                    (await Command(preview,"git",["apply","--index","--whitespace=nowarn","--",patchFile],30,ct)).ExitCode!=0)
                    return await Finish(SdkPatchValidationOutcome.Incomplete,"Could not stage preflight.");
                var staged=await Command(preview,"git",["diff","--cached","--binary","HEAD","--"],30,ct);
                if(staged.Truncated || staged.ExitCode!=0 || staged.Output!=expectedDiff.Output)
                    return await Finish(SdkPatchValidationOutcome.Incomplete,"Preflight source drift.");
                foreach(var check in plan.PreflightChecks)
                {
                    var run=await Command(preview,check.Executable,check.Arguments,check.TimeoutSeconds,ct);
                    await HarnessFiles.Publish(Path.Combine(directory,"preflight-"+check.Name+".json"),run,CancellationToken.None);
                    if(run.TimedOut || run.Truncated || run.ExitCode!=0)
                        return await Finish(SdkPatchValidationOutcome.Rejected,"Preflight failed: "+check.Name);
                }
            }
            if (!await RunNonTargetChecks("candidate")) return await Finish(SdkPatchValidationOutcome.Rejected, "Non-target behavior regression detected; no patch approved.");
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
    internal static async Task<bool> CloneAtCommitAsync(string repository, string baseCommit, string destination, CancellationToken ct)
    {
        var parent = Path.GetDirectoryName(destination) ?? throw new ArgumentException("Invalid clone destination.");
        Directory.CreateDirectory(parent);
        var cloned = await Command(parent, "git", ["clone", "--no-hardlinks", "--no-checkout", "--quiet", "--", repository, destination], 60, ct);
        if (cloned.ExitCode != 0) return false;
        var checkout = await Command(destination, "git", ["-c", "core.hooksPath=/dev/null", "checkout", "--quiet", "--detach", baseCommit], 60, ct);
        if (checkout.ExitCode != 0) return false;
        // Some historical commits store CRLF blobs and also request text normalization.
        // Only override a clone-local attribute if the checkout is byte-identical to HEAD.
        var dirty = await Command(destination, "git", ["diff", "--name-only", "-z", "HEAD", "--"], 30, ct);
        if (dirty.ExitCode != 0 || dirty.Truncated) return false;
        if (dirty.Output.Length == 0) return true;
        var names = dirty.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (names.Length > 16) return false;
        foreach (var file in names)
        {
            SdkPatchRules.Path(file);
            if (new FileInfo(Path.Combine(destination, file)).LinkTarget != null) return false;
            var expected = await Command(destination, "git", ["rev-parse", "HEAD:" + file], 30, ct);
            var raw = await Command(destination, "git", ["hash-object", "--no-filters", "--", file], 30, ct);
            var eol = await Command(destination, "git", ["ls-files", "--eol", "--", file], 30, ct);
            if (expected.ExitCode != 0 || raw.ExitCode != 0 || raw.Output != expected.Output ||
                eol.ExitCode != 0 || !Regex.IsMatch(eol.Output, @"^i/crlf +w/crlf +attr/text eol=crlf\s")) return false;
        }
        await File.AppendAllLinesAsync(Path.Combine(destination, ".git", "info", "attributes"),
            names.Select(file => "/" + file + " -text !eol"), ct);
        return (await Command(destination, "git", ["diff", "--exit-code", "HEAD", "--"], 30, ct)).ExitCode == 0;
    }

    internal static void ValidateCommands(SdkRepositoryCheck[] checks)
    {
        if (checks.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count() != checks.Length || checks.Any(c => c is null || !Regex.IsMatch(c.Name, "\\A[a-z0-9-]{1,64}\\z")
            || string.IsNullOrWhiteSpace(c.Executable) || c.Executable.Length > 1024 || c.Arguments.Count > 64 || c.Arguments.Any(a => a is null || a.Length > 4096)
            || c.TimeoutSeconds is < 1 or > 120 || c.BaselineExpectedExitCode is < 0 or > 255 || c.CandidateExpectedExitCode != 0)) throw new ArgumentException("Checks must be bounded host-owned commands; candidate checks must pass.");
    }

    internal static SdkPatchValidationPlan Freeze(SdkPatchValidationPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan); SdkPatchRules.Commit(plan.BaseCommit); ArgumentException.ThrowIfNullOrWhiteSpace(plan.Repository);
        ArgumentNullException.ThrowIfNull(plan.AllowedFiles); ArgumentNullException.ThrowIfNull(plan.Checks);
        if (plan.AllowedFiles.Count is < 1 or > 16 || plan.Checks.Count is < 1 or > 16 || plan.Timeout <= TimeSpan.Zero || plan.Timeout > TimeSpan.FromMinutes(30)) throw new ArgumentException("Invalid SDK validation plan.");
        foreach (var path in plan.AllowedFiles) SdkPatchRules.Path(path);
        if(plan.PreflightChecks is not {Count:<=16} || plan.PreflightChecks.Any(c=>c==null ||
            !Path.IsPathFullyQualified(c.Executable) || c.BaselineExpectedExitCode!=0))
            throw new ArgumentException("Require bounded, absolute host preflight commands.");
        if (plan.NonTargetChecks is not { Count: <= 16 } || plan.NonTargetChecks.Any(c => c == null ||
            !Path.IsPathFullyQualified(c.Executable) || c.BaselineExpectedExitCode != 0 || c.CandidateExpectedExitCode != 0))
            throw new ArgumentException("Require bounded, absolute host non-target regression commands.");
        foreach (var check in plan.NonTargetChecks)
            if (check.Protects is {} site)
            {
                SdkPatchRules.Path(site.Path);
                if (site.Line < 1 || string.IsNullOrWhiteSpace(site.Name))
                    throw new ArgumentException("Invalid protected declaration.");
            }
        if (plan.AllowedDeclarations is not { Count: <= 64 })
            throw new ArgumentException("Require bounded declaration boundaries.");
        var declarations = plan.AllowedDeclarations.Select(d =>
        {
            if (d is null || string.IsNullOrWhiteSpace(d.Name) || d.Name.Length > 128 || d.StartLine < 1 || d.EndLine < d.StartLine)
                throw new ArgumentException("Invalid declaration boundary scope.");
            SdkPatchRules.Path(d.Path);
            return d;
        }).ToArray();
        var checks = plan.Checks.Concat(plan.PreflightChecks).Concat(plan.NonTargetChecks).Select(c => c with { Arguments = Array.AsReadOnly(c.Arguments.ToArray()) }).ToArray();
        ValidateCommands(checks);
        var preflightEnd = plan.Checks.Count + plan.PreflightChecks.Count;
        return plan with
        {
            Repository = Path.GetFullPath(plan.Repository),
            BaseCommit = plan.BaseCommit.ToLowerInvariant(),
            AllowedFiles = Array.AsReadOnly(plan.AllowedFiles.ToArray()),
            Checks = Array.AsReadOnly(checks[..plan.Checks.Count]),
            PreflightChecks = Array.AsReadOnly(checks[plan.Checks.Count..preflightEnd]),
            NonTargetChecks = Array.AsReadOnly(checks[preflightEnd..]),
            AllowedDeclarations = Array.AsReadOnly(declarations)
        };
    }
    private static void ValidatePatchText(string patch)
    {
        if (string.IsNullOrWhiteSpace(patch) || Encoding.UTF8.GetByteCount(patch) > 262144 || patch.Contains('\0')
            || Regex.IsMatch(patch, "^(?:rename from |rename to |copy from |copy to )", RegexOptions.Multiline | RegexOptions.CultureInvariant)
            || patch.Contains("GIT binary patch", StringComparison.Ordinal) || patch.Contains(" 120000", StringComparison.Ordinal) || patch.Contains(" 160000", StringComparison.Ordinal))
            throw new InvalidDataException("Require a bounded text patch without symlink/submodule modes.");
    }
    internal sealed record ProcessOutput(int ExitCode, bool TimedOut, string Output, bool Truncated, decimal Seconds);
    internal static async Task<ProcessOutput> Command(string directory, string executable, IReadOnlyList<string> arguments, int seconds, CancellationToken ct, int outputLimit=65536)
    {
        var start = new ProcessStartInfo(executable) { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        // Git for Windows defaults core.longpaths to false, so clone object/pack
        // writes fail once nested validation directories exceed MAX_PATH (260).
        // It also defaults core.autocrlf to true, which checks LF blobs out as CRLF
        // and breaks isolated edit anchors plus git grep line-end matches.
        if (IsGitExecutable(executable))
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("core.longpaths=true");
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("core.autocrlf=false");
        }
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        foreach (var key in start.Environment.Keys.ToArray())
        {
            // Git's command-line config uses GIT_CONFIG_KEY_n. Stripping names that
            // contain KEY while leaving GIT_CONFIG_COUNT set makes git refuse to start.
            if (key.StartsWith("GIT_CONFIG", StringComparison.OrdinalIgnoreCase)) continue;
            if (new[] { "KEY", "TOKEN", "SECRET", "PASSWORD" }.Any(s => key.Contains(s, StringComparison.OrdinalIgnoreCase))) start.Environment.Remove(key);
            // Host process injection hooks must not leak into isolated repository checks.
            if (key.Equals("DOTNET_STARTUP_HOOKS", StringComparison.OrdinalIgnoreCase)
                || key.Equals("DOTNET_STARTUP_HOOKS_DIAGNOSTICS", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("CORECLR_PROFILER", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("COR_PROFILER", StringComparison.OrdinalIgnoreCase)
                || key.Equals("CORECLR_ENABLE_PROFILING", StringComparison.OrdinalIgnoreCase)
                || key.Equals("COR_ENABLE_PROFILING", StringComparison.OrdinalIgnoreCase)
                || key.Equals("LD_PRELOAD", StringComparison.OrdinalIgnoreCase)
                || key.Equals("DYLD_INSERT_LIBRARIES", StringComparison.OrdinalIgnoreCase))
                start.Environment.Remove(key);
        }
        start.Environment["GIT_TERMINAL_PROMPT"] = "0"; start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        var clock = Stopwatch.StartNew(); using var process = Process.Start(start) ?? throw new IOException("Cannot start host repository check.");
        async Task<(string Text, bool Truncated)> Read(StreamReader reader)
        {
            var result = new StringBuilder(); var buffer = new char[4096]; int count; bool truncated = false;
            while ((count = await reader.ReadAsync(buffer)) > 0)
            { var keep = Math.Min(count, Math.Max(0, outputLimit - result.Length)); result.Append(buffer, 0, keep); truncated |= keep < count; }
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
    private static bool IsGitExecutable(string executable)
    {
        var name = Path.GetFileName(executable.AsSpan());
        return name.Equals("git", StringComparison.OrdinalIgnoreCase) || name.Equals("git.exe", StringComparison.OrdinalIgnoreCase);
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
