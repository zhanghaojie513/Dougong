using System.Diagnostics;

namespace Dougong.Evolution.Tests;

public sealed class RepositoryEditBoundaryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "repo-edit-boundary-" + Guid.NewGuid().ToString("N"));
    private string Source => Path.Combine(_root, "source");

    public void Dispose() => OwnedTestDirectory.Delete(_root);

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

    private async Task<string> SetupPythonRepo()
    {
        Directory.CreateDirectory(Source);
        var code = string.Join('\n',
            "def cube_volume(side):",
            "    return side * side * side",
            "",
            "def neighbor_area(width):",
            "    return width * width",
            "") ;
        await File.WriteAllTextAsync(Path.Combine(Source, "shapes.py"), code);
        foreach (var args in new[]
        {
            new[] { "init", "-q" },
            ["config", "user.email", "fixture@example.invalid"],
            ["config", "user.name", "Fixture"],
            ["add", "."],
            ["-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "commit", "-qm", "init"]
        })
            Assert.Equal(0, (await Git(Source, args)).Code);
        return (await Git(Source, "rev-parse", "HEAD")).Text.Trim();
    }

    private static string GitExe(string dir) =>
        Git(dir, "--exec-path").GetAwaiter().GetResult().Text.Trim() is { } p
            ? Path.Combine(p, OperatingSystem.IsWindows() ? "git.exe" : "git")
            : "git";

    [Fact]
    public void ComputeSpanTracksPythonAndJavaScriptDeclarationBoundaries()
    {
        var py = string.Join('\n',
            "def first(x):",
            "    \"\"\"Docstring.\"\"\"",
            "    if x < 0:",
            "        return 0",
            "    return x",
            "",
            "def second(y):",
            "    return y * 2");
        Assert.Equal(new SdkDeclarationScope("m.py", "first", 1, 5),
            RepositoryEditBoundary.ComputeSpan(new("m.py", 1, "first"), py));
        Assert.Equal(new SdkDeclarationScope("m.py", "second", 7, 8),
            RepositoryEditBoundary.ComputeSpan(new("m.py", 7, "second"), py));

        var js = string.Join('\n',
            "function alpha(v) {",
            "    const label = \"}\"; // }",
            "    return v + label;",
            "}",
            "",
            "function beta(v) {",
            "    return v * 2;",
            "}");
        Assert.Equal(new SdkDeclarationScope("m.js", "alpha", 1, 4),
            RepositoryEditBoundary.ComputeSpan(new("m.js", 1, "alpha"), js));
        Assert.Equal(new SdkDeclarationScope("m.js", "beta", 6, 8),
            RepositoryEditBoundary.ComputeSpan(new("m.js", 6, "beta"), js));
    }

    [Fact]
    public void ValidateEditsAllowsSingleAndExplicitMultiTargetButBlocksNeighborsAndCrossings()
    {
        var scopes = new[]
        {
            new SdkDeclarationScope("shapes.py", "cube_volume", 1, 3),
            new SdkDeclarationScope("shapes.py", "neighbor_area", 5, 7)
        };

        // Positive: each edit strictly inside one allowed declaration.
        RepositoryEditBoundary.ValidateEdits([
            new("shapes.py", 2, 2, "    return side ** 3"),
            new("shapes.py", 6, 6, "    return width * width")
        ], scopes);

        // Negative: spans across both allowed declarations.
        Assert.Throws<InvalidDataException>(() =>
            RepositoryEditBoundary.ValidateEdits([new("shapes.py", 2, 6, "x")], scopes));

        // Negative: touches disallowed neighbor when only cube_volume is authorized.
        Assert.Throws<InvalidDataException>(() =>
            RepositoryEditBoundary.ValidateEdits([new("shapes.py", 6, 6, "x")], [scopes[0]]));

        // Negative: targets disallowed file.
        Assert.Throws<InvalidDataException>(() =>
            RepositoryEditBoundary.ValidateEdits([new("other.py", 1, 1, "x")], scopes));

        // Negative: empty allowed declarations.
        Assert.Throws<InvalidDataException>(() =>
            RepositoryEditBoundary.ValidateEdits([new("shapes.py", 2, 2, "x")], []));
    }

    [Fact]
    public void ValidatePatchDiffRejectsNeighborCrossDeclarationAndLeadingInsertions()
    {
        var cubeOnly = new[] { new SdkDeclarationScope("shapes.py", "cube_volume", 1, 2) };

        const string valid = "diff --git a/shapes.py b/shapes.py\n--- a/shapes.py\n+++ b/shapes.py\n@@ -2 +2 @@\n-    return side * side * side\n+    return abs(side) ** 3\n";
        Assert.Null(RepositoryEditBoundary.ValidatePatchDiff(valid, cubeOnly));

        const string neighbor = "diff --git a/shapes.py b/shapes.py\n--- a/shapes.py\n+++ b/shapes.py\n@@ -5 +5 @@\n-    return width * width\n+    return 0\n";
        Assert.Contains("non-target", RepositoryEditBoundary.ValidatePatchDiff(neighbor, cubeOnly));

        const string crossing = "diff --git a/shapes.py b/shapes.py\n--- a/shapes.py\n+++ b/shapes.py\n@@ -2,4 +2,4 @@\n-a\n+b\n";
        Assert.Contains("crosses", RepositoryEditBoundary.ValidatePatchDiff(crossing, cubeOnly));

        const string leadingInsert = "diff --git a/shapes.py b/shapes.py\n--- a/shapes.py\n+++ b/shapes.py\n@@ -0,0 +1 @@\n+# injected\n";
        Assert.Contains("before the first declaration", RepositoryEditBoundary.ValidatePatchDiff(leadingInsert, cubeOnly));

        const string wrongFile = "diff --git a/other.py b/other.py\n--- a/other.py\n+++ b/other.py\n@@ -1 +1 @@\n-a\n+b\n";
        Assert.Contains("without allowed declarations", RepositoryEditBoundary.ValidatePatchDiff(wrongFile, cubeOnly));
    }

    [Fact]
    public void ResolveHonorsHostExplicitScopesAndExplicitMultiTargetIssues()
    {
        var files = new Dictionary<string, string>
        {
            ["shapes.py"] = "def cube_volume(side):\n    return side ** 3\n\ndef sphere_volume(radius):\n    return radius ** 3\n\ndef unrelated(x):\n    return x"
        };
        var sites = new[]
        {
            new RepositoryUpstream.Site("shapes.py", 1, "cube_volume"),
            new RepositoryUpstream.Site("shapes.py", 4, "sphere_volume"),
            new RepositoryUpstream.Site("shapes.py", 7, "unrelated")
        };

        // Explicit multi-target names in issue authorize both named functions and exclude unrelated.
        var multi = RepositoryEditBoundary.Resolve(
            "Fix negative input handling in cube_volume and sphere_volume.",
            sites, files);
        Assert.Equal("explicit-multi-target", multi.Mode);
        Assert.Equal(["cube_volume", "sphere_volume"], multi.Allowed.Select(d => d.Name).ToArray());

        // Host explicit scopes take highest precedence.
        var host = new[] { new SdkDeclarationScope("shapes.py", "unrelated", 7, 8) };
        var resolved = RepositoryEditBoundary.Resolve("Fix cube_volume.", sites, files, host);
        Assert.Equal("host-explicit", resolved.Mode);
        Assert.Equal(host, resolved.Allowed);

        // Sole candidate site resolves cleanly without needing policy selection.
        var sole = RepositoryEditBoundary.Resolve("Fix volume.", [sites[0]], files);
        Assert.Equal("sole-site", sole.Mode);
        Assert.Single(sole.Allowed);
        Assert.Equal("cube_volume", sole.Allowed[0].Name);

        // Exact identifier locks policy-single-target.
        var exact = RepositoryEditBoundary.Resolve("Fix cube_volume for negative input.", sites, files);
        Assert.Equal("policy-single-target", exact.Mode);
        Assert.Single(exact.Allowed);
        Assert.Equal("cube_volume", exact.Allowed[0].Name);

        // Heuristic ranked-by-evidence must NOT hard-lock sibling candidates; it resolves to single-choice
        // so the model may still select any one candidate while all candidates remain protected.
        var heuristic = RepositoryEditBoundary.Resolve("Fix cube volume for negative input.", sites, files);
        Assert.Equal("single-choice", heuristic.Mode);
        Assert.Equal("cube_volume", heuristic.SelectedName);
        Assert.Equal(3, heuristic.Allowed.Length);
        var required = RepositoryProtection.Required(sites, [], heuristic);
        Assert.Equal(3, required.Length);
    }

    [Fact]
    public async Task ValidatorEnforcesDeclarationBoundariesAndIndependentNonTargetChecks()
    {
        var commit = await SetupPythonRepo();
        var git = GitExe(Source);
        var validator = new SdkPatchValidator(Path.Combine(_root, "validation"));
        var captured = await validator.CaptureSourceAsync(Source, commit, ["shapes.py"]);

        var basePlan = new SdkPatchValidationPlan(
            Source,
            commit,
            ["shapes.py"],
            [new("target-check", git, ["grep", "-F", "side ** 3", "--", "shapes.py"], BaselineExpectedExitCode: 1)])
        {
            AllowedDeclarations = [new("shapes.py", "cube_volume", 1, 2)],
            NonTargetChecks = [new("neighbor-check", git, ["grep", "-F", "return width * width", "--", "shapes.py"], 0, 0)]
        };

        // Positive: only target declaration changes; both target and non-target checks pass.
        var goodPatch = HarnessSourceEdits.CreatePatch(captured, [
            new("shapes.py", captured.Files["shapes.py"].Replace("side * side * side", "side ** 3"))
        ]);
        var ok = await validator.ValidateAsync(basePlan, goodPatch);
        Assert.Equal(SdkPatchValidationOutcome.ReviewReady, ok.Outcome);
        Assert.True(ok.ImprovementObserved);
        Assert.Contains(ok.Checks, c => c.Phase == "baseline-nontarget" && c.Name == "neighbor-check");
        Assert.Contains(ok.Checks, c => c.Phase == "candidate-nontarget" && c.Name == "neighbor-check");

        // Negative: target check would pass, but patch also edits neighbor_area outside AllowedDeclarations.
        var boundaryViolationPatch = HarnessSourceEdits.CreatePatch(captured, [
            new("shapes.py", captured.Files["shapes.py"]
                .Replace("side * side * side", "side ** 3")
                .Replace("return width * width", "return 0"))
        ]);
        var rejectedBoundary = await validator.ValidateAsync(basePlan, boundaryViolationPatch);
        Assert.Equal(SdkPatchValidationOutcome.Rejected, rejectedBoundary.Outcome);
        Assert.Contains("non-target", rejectedBoundary.Reason);

        // Negative: non-target behavioral check fails even when patch stays inside AllowedDeclarations.
        var failingNonTargetPlan = basePlan with
        {
            NonTargetChecks = [new("neighbor-check", git, ["grep", "-F", "return side * side * side", "--", "shapes.py"], 0, 0)]
        };
        var rejectedBehavior = await validator.ValidateAsync(failingNonTargetPlan, goodPatch);
        Assert.Equal(SdkPatchValidationOutcome.Rejected, rejectedBehavior.Outcome);
        Assert.Contains("Non-target behavior regression", rejectedBehavior.Reason);

        // Negative: invalid declaration span rejected by Freeze.
        var badSpanPlan = basePlan with { AllowedDeclarations = [new("shapes.py", "cube_volume", 5, 2)] };
        await Assert.ThrowsAsync<ArgumentException>(() => validator.ValidateAsync(badSpanPlan, goodPatch));
    }

    [Fact]
    public async Task DependencyProtectionIsRequiredBeforeDispatchAndCheckedBeforeScoring()
    {
        await SetupPythonRepo();
        const string code = "def invoice(count):\n    return rebate(count)\n\ndef rebate(count):\n    return count * 2\n";
        await File.WriteAllTextAsync(Path.Combine(Source,"account.py"),code);
        Assert.Equal(0,(await Git(Source,"add","account.py")).Code);
        Assert.Equal(0,(await Git(Source,"-c","commit.gpgsign=false","-c","core.hooksPath=/dev/null","commit","-qm","fixture")).Code);
        var commit=(await Git(Source,"rev-parse","HEAD")).Text.Trim();
        var git=GitExe(Source);
        var plan=new SdkPatchValidationPlan(Source,commit,[],
            [new("behavior",git,["grep","-F","count * 3","--","account.py"],1)]);
        RepositoryRepair Repair(SdkPatchValidationPlan approved)
        {
            var batch=new RepositoryRepairBatch([new("bill","Fix invoice.",new(),approved){Upstream=true,SymptomOnly=true}],
                [new(new string('e',40),"Previous change","-old",[false,true],[true,true])]);
            var raw=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(batch);
            return new(raw,Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw)));
        }
        var scratch=Path.Combine(_root,"probe");
        var repair=Repair(plan);
        var dependency=Assert.Single(await repair.RequiredProtectionAsync("bill",scratch));
        Assert.Equal(new RepositoryUpstream.Site("account.py",4,"rebate"),dependency);
        await Assert.ThrowsAsync<InvalidDataException>(()=>repair.CheckReadinessAsync("bill",scratch));
        await Assert.ThrowsAsync<InvalidDataException>(()=>repair.RunAsync("bill",false,scratch,null!,_=>throw new Exception(),
            firstOnly:true,coordinated:true));
        Assert.Empty(Directory.GetFiles(scratch,"intent-*.json",SearchOption.AllDirectories));
        Assert.Single(Directory.GetFiles(scratch,"protection.json",SearchOption.AllDirectories));
        plan=plan with {NonTargetChecks=[new("protect-rebate",git,["grep","-F","count * 2","--","account.py"]){Protects=dependency}]};
        await Repair(plan).CheckReadinessAsync("bill",scratch);
        var validator=new SdkPatchValidator(scratch);
        var before=await validator.CaptureSourceAsync(Source,commit,["account.py"]);
        async Task<SdkPatchValidationResult> Grade(string text)=>await validator.ValidateAsync(
            plan with {AllowedFiles=["account.py"]}, HarnessSourceEdits.CreatePatch(before,[new("account.py",text)]));
        var rejected=await Grade(code.Replace("count * 2","count * 3"));
        Assert.Equal(SdkPatchValidationOutcome.Rejected,rejected.Outcome);
        Assert.False(rejected.ImprovementObserved);
        Assert.Single(rejected.Checks);
        Assert.Equal(2,rejected.Protection.Count);
        var accepted=await Grade(code.Replace("return rebate(count)","return count * 3"));
        Assert.Equal(SdkPatchValidationOutcome.ReviewReady,accepted.Outcome);
        Assert.Equal(2,accepted.Checks.Count);
        Assert.Equal(2,accepted.Protection.Count);
    }
}
