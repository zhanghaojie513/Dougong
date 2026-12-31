using Microsoft.Extensions.AI;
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
    public async Task ReadinessExcludesOversizeBlobsBeforeExpansionAndCreatesNoClaims()
    {
        await Setup();
        await File.WriteAllTextAsync(Path.Combine(Source,"generated.js"),"function billing(value) {\n"+new string(' ',140000)+"return value;\n}");
        await File.WriteAllTextAsync(Path.Combine(Source,"compute.py"),"def billing(amount):\n    return amount * 2\n");
        Assert.Equal(0,(await Run(Source,"add",".")).Code);
        Assert.Equal(0,(await Run(Source,"-c","commit.gpgsign=false","-c","core.hooksPath=/dev/null","commit","-qm","blobs")).Code);
        var commit=(await Run(Source,"rev-parse","HEAD")).Text.Trim();
        var index=await SdkPatchValidator.SymptomIndex(Source,commit,default);
        Assert.DoesNotContain("generated.js",index);
        Assert.Contains("compute.py",index);
        var exe=Path.Combine((await Run(Source,"--exec-path")).Text.Trim(),OperatingSystem.IsWindows()?"git.exe":"git");
        var plan=new SdkPatchValidationPlan(Source,commit,[],[new("behavior",exe,["status"],1)]);
        var batch=new RepositoryRepairBatch([new("invoice","Billing amount is wrong.",new(),plan){Upstream=true,SymptomOnly=true}],
            [new(new string('e',40),"Prior calculation","-return subtotal",[true,false],[true,true])]);
        var raw=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(batch);
        var repair=new RepositoryRepair(raw,Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw)));
        var scratch=Path.Combine(_root,"readiness");
        await repair.CheckReadinessAsync("invoice",scratch);
        Assert.Empty(Directory.EnumerateFileSystemEntries(scratch));
    }

    [Theory]
    [InlineData(false,"localization")]
    [InlineData(true,"usage")]
    public async Task ExceptionsLeaveBoundReceiptsWithoutReleasingClaim(bool dispatched,string stage)
    {
        await Setup();
        await File.WriteAllTextAsync(Path.Combine(Source,"amount.py"),"def invoice(amount):\n    return amount * 2\n");
        Assert.Equal(0,(await Run(Source,"add","amount.py")).Code);
        Assert.Equal(0,(await Run(Source,"-c","commit.gpgsign=false","-c","core.hooksPath=/dev/null","commit","-qm","receipt")).Code);
        var commit=(await Run(Source,"rev-parse","HEAD")).Text.Trim();
        var exe=Path.Combine((await Run(Source,"--exec-path")).Text.Trim(),OperatingSystem.IsWindows()?"git.exe":"git");
        var plan=new SdkPatchValidationPlan(Source,commit,[],[new("behavior",exe,["status"],1)]);
        var batch=new RepositoryRepairBatch([new("task",dispatched?"Invoice amount wrong.":"Unrelated zephyrs",new(),plan){Upstream=true,SymptomOnly=true}],
            [new(new string('e',40),"Prior calculation","-return subtotal",[true,false],[true,true])]);
        var bytes=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(batch);
        var repair=new RepositoryRepair(bytes,Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)));
        using var client=new FixedRate();
        Task Attempt()=>repair.RunAsync("task",false,_root,client,_=>throw new InvalidDataException("sensitive"),firstOnly:true,coordinated:true);
        await Assert.ThrowsAsync<InvalidDataException>(Attempt);
        var folder=Path.Combine(_root,repair.Digest,"task","baseline");
        var receipt=await File.ReadAllTextAsync(Path.Combine(folder,dispatched?"failure.json":"preparation-failure.json"));
        Assert.DoesNotContain("sensitive",receipt);
        var obj=System.Text.Json.JsonDocument.Parse(receipt).RootElement;
        Assert.Equal(stage,obj.GetProperty("stage").GetString());
        Assert.Equal(dispatched,obj.GetProperty("dispatched").GetBoolean());
        Assert.Equal(dispatched,File.Exists(Path.Combine(folder,"intent-1.json")));
        await Assert.ThrowsAsync<IOException>(Attempt);
    }

    [Theory]
    [InlineData("2",SdkPatchValidationOutcome.ReviewReady)]
    [InlineData("9",SdkPatchValidationOutcome.Rejected)]
    public async Task PreflightIsSeparateFromScoring(string expected,SdkPatchValidationOutcome outcome)
    {
        var git=(await Run(Directory.GetCurrentDirectory(),"--exec-path")).Text.Trim();
        var exe=Path.Combine(git,OperatingSystem.IsWindows()?"git.exe":"git");
        var plan=FastPlan(await Setup()) with { PreflightChecks=[
            new("syntax",exe,["diff","--cached","--check"]),
            new("smoke",exe,["grep","-F","Answer = "+expected,"--","Value.cs"])] };
        var result=await new SdkPatchValidator(Path.Combine(_root,"preview")).ValidateAsync(plan,Patch);
        Assert.Equal(outcome,result.Outcome);
        Assert.Equal(expected=="2"?2:1,result.Checks.Count);
        Assert.True(File.Exists(Path.Combine(result.Directory,"preflight-smoke.json")));
        Assert.Equal(Old,await File.ReadAllTextAsync(Path.Combine(Source,"Value.cs")));
    }

    [Fact]
    public async Task Case_alias_on_a_target_is_rejected_before_either_check()
    {
        await Setup();
        var blob=(await Run(Source,"rev-parse","HEAD:Value.cs")).Text.Trim();
        Assert.Equal(0,(await Run(Source,"-c","core.ignorecase=false","update-index","--add","--cacheinfo","100644",blob,"value.cs")).Code);
        Assert.Equal(0,(await Run(Source,"-c","commit.gpgsign=false","-c","core.hooksPath=/dev/null","commit","-qm","alias")).Code);
        var commit=(await Run(Source,"rev-parse","HEAD")).Text.Trim();
        var validator=new SdkPatchValidator(Path.Combine(_root,"validation"));
        var result=await validator.ValidateAsync(FastPlan(commit),Patch);
        Assert.Equal(SdkPatchValidationOutcome.Incomplete,result.Outcome);
        Assert.Empty(result.Checks);
    }

    [Fact]
    public async Task Canonical_patch_checks_only_introduced_whitespace()
    {
        await Setup();
        var old="// legacy  \n"+Old;
        await File.WriteAllTextAsync(Path.Combine(Source,"Value.cs"),old);
        Assert.Equal(0,(await Run(Source,"-c","commit.gpgsign=false","-c","core.hooksPath=/dev/null","commit","-qam","legacy")).Code);
        var commit=(await Run(Source,"rev-parse","HEAD")).Text.Trim();
        var validator=new SdkPatchValidator(Path.Combine(_root,"validation"));
        var captured=await validator.CaptureSourceAsync(Source,commit,["Value.cs"]);
        var plan=FastPlan(commit);
        string Diff(string value)=>HarnessSourceEdits.CreatePatch(captured,[new("Value.cs",old.Replace("1;",value))]);
        Assert.Equal(SdkPatchValidationOutcome.ReviewReady,(await validator.ValidateAsync(plan,Diff("2;"))).Outcome);
        var rejected=await validator.ValidateAsync(plan,Diff("2;  \n"));
        Assert.Equal(SdkPatchValidationOutcome.Rejected,rejected.Outcome);
        Assert.Contains("whitespace",rejected.Reason);
    }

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
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(Old), await File.ReadAllBytesAsync(Path.Combine(result.Directory, "baseline", "Value.cs")));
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
    public void Dispose() { OwnedTestDirectory.Delete(_root); }
    [Fact]
    public void OutputAllowancePreservesSourceBudgetAndOnlyRaisesRetriesAfterTruncation()
    {
        Assert.Equal(12288,RepositoryRepair.OutputLimit(12288,8192,16384,false));
        Assert.Equal(16384,RepositoryRepair.OutputLimit(12288,8192,16384,true));
        Assert.Equal(8192,RepositoryRepair.OutputLimit(8192,null,null,true));
        Assert.Throws<InvalidDataException>(()=>RepositoryRepair.OutputLimit(8192,0,null,false));
        Assert.Throws<InvalidDataException>(()=>RepositoryRepair.OutputLimit(8192,null,3000001,false));
    }

    [Theory]
    [InlineData(null,false)]
    [InlineData(16384,false)]
    [InlineData(16384,true)]
    public async Task SymptomRepairUsesBoundedContextForOversizedPythonModule(int? allowance,bool truncate)
    {
        await Setup();
        var body=string.Concat(Enumerable.Repeat("# unrelated details outside the scope\n",5000))+
            "def rate(amount):\n    return amount * 2\n\ndef other():\n    pass\n";
        await File.WriteAllTextAsync(Path.Combine(Source,"billing.py"),body);
        Assert.Equal(0,(await Run(Source,"add","billing.py")).Code);
        Assert.Equal(0,(await Run(Source,"-c","commit.gpgsign=false","-c","core.hooksPath=/dev/null","commit","-qm","large")).Code);
        var commit=(await Run(Source,"rev-parse","HEAD")).Text.Trim();
        var plan=new SdkPatchValidationPlan(Source,commit,[],
            [new("check",Path.Combine((await Run(Source,"--exec-path")).Text.Trim(),OperatingSystem.IsWindows()?"git.exe":"git"),["grep","-F","amount * 3","--","billing.py"],BaselineExpectedExitCode:1)]);
        var batch=new RepositoryRepairBatch([new("billing","Rate must triple the amount.",new(),plan){Upstream=true,SymptomOnly=true}],
            [new(new string('b',40),"Other behavior","-other",[true,false],[true,true])]);
        var raw=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(batch);
        var harness=new RepositoryRepair(raw,Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw)))
            { OutputTokenFloor=allowance,TruncationRetryTokenFloor=32768 };
        using var model=new FixedRate(allowance??8192,truncate);
        if(truncate)
        {
            await Assert.ThrowsAsync<InvalidDataException>(()=>harness.RunAsync("billing",false,
                Path.Combine(_root,"result"),model,_=>new(12,null,"PLAN"),firstOnly:true,coordinated:true));
            var dir=Path.Combine(_root,"result",harness.Digest,"billing","baseline");
            Assert.False(File.Exists(Path.Combine(dir,"intent-2.json")));
            Assert.False(File.Exists(Path.Combine(dir,"application-1.json")));
            foreach(var file in new[]{"intent-1.json","request-1.json"})
            {
                using var doc=System.Text.Json.JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(dir,file)));
                Assert.Equal(16384,doc.RootElement.GetProperty("requestedOutputTokens").GetInt32());
            }
            return;
        }
        var run=await harness.RunAsync("billing",false,Path.Combine(_root,"result"),model,_=>new(12,null,"PLAN"),
            firstOnly:true,coordinated:true);
        Assert.True(run.Validation.Outcome==SdkPatchValidationOutcome.ReviewReady, run.Validation.Outcome+": "+run.Validation.Reason);
        Assert.Equal(body,await File.ReadAllTextAsync(Path.Combine(Source,"billing.py")));
    }

    [Theory]
    [InlineData(3,"local")]
    [InlineData(4,"direct")]
    public async Task SelectiveRepairValidatesBeforePayingAndFallsBackOnce(int multiplier,string route)
    {
        await Setup();
        const string body="def rate(amount):\n    return amount * 2\n";
        await File.WriteAllTextAsync(Path.Combine(Source,"billing.py"),body);
        Assert.Equal(0,(await Run(Source,"add","billing.py")).Code);
        Assert.Equal(0,(await Run(Source,"-c","commit.gpgsign=false","-c","core.hooksPath=/dev/null","commit","-qm","fixture")).Code);
        var commit=(await Run(Source,"rev-parse","HEAD")).Text.Trim();
        var git=Path.Combine((await Run(Source,"--exec-path")).Text.Trim(),OperatingSystem.IsWindows()?"git.exe":"git");
        var plan=new SdkPatchValidationPlan(Source,commit,[],[
            new("changed",git,["grep","-F","amount *","--","billing.py"],0),
            new("regression",git,["grep","-E","amount [*] [34]","--","billing.py"],1),
            new("independent",git,["grep","-F","amount * 3","--","billing.py"],1)]);
        var manifest=new RepositoryRepairBatch([new("billing","Rate must triple the amount.",new(),plan)
            {Upstream=true,SymptomOnly=true}],[]);
        var bytes=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(manifest);
        var harness=new RepositoryRepair(bytes,HarnessFiles.Hash(bytes));
        var selection=new RepositorySelection("fresh",["training"],
            [new(new string('c',40),body,body.Replace("* 2","* "+multiplier))],[],1,0);
        using var model=new FixedRate();
        Task<RepositorySelectionResult> RunOnce()=>harness.RunSelectiveAsync("billing",_root,
            model,_=>new(12,null,"PLAN"),selection);
        var result=await RunOnce();
        Assert.Equal(route,result.Route);
        Assert.Equal(route=="local"?0:1,result.Run.Bills.Length);
        Assert.Equal(SdkPatchValidationOutcome.ReviewReady,result.Run.Validation.Outcome);
        Assert.Equal(route=="local"?SdkPatchValidationOutcome.ReviewReady:SdkPatchValidationOutcome.Rejected,
            result.Local!.Outcome);
        Assert.Equal(body,await File.ReadAllTextAsync(Path.Combine(Source,"billing.py")));
        await Assert.ThrowsAsync<IOException>(RunOnce);
    }

    private sealed class FixedRate(int limit=8192,bool truncate=false) : IChatClient
    {
        public void Dispose(){}
        public object? GetService(Type serviceType,object? serviceKey=null)=>null;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,ChatOptions? options=null,
            CancellationToken cancellationToken=default)
        {
            var prompt=messages.Last().Text;
            Assert.DoesNotContain("unrelated details",prompt);
            var match=System.Text.RegularExpressions.Regex.Match(prompt,@"(?m)^([0-9A-F]{8})\|    return amount \* 2\r?$");
            Assert.True(match.Success);
            Assert.Equal(limit,options?.MaxOutputTokens);
            var args=new Dictionary<string,object?> {["edits"]=new[]{new{target=match.Groups[1].Value,op="replace",lines=new[]{new{depth=0,code="return amount * 3"}}}}};
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
                [new FunctionCallContent("call","submit_fix",args)])){FinishReason=truncate?ChatFinishReason.Length:null,Usage=new UsageDetails{TotalTokenCount=12}});
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options=null,CancellationToken cancellationToken=default)=>throw new NotSupportedException();
    }
}
