using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private static string[] StructuralArms(int repeat) => repeat==1 ? ["current","precommit-build"] : ["precommit-build","current"];

    internal static async Task<int> CheckPrecommitCompilationAsync(CancellationToken ct)
    {
        var repo=new DirectoryInfo(AppContext.BaseDirectory);
        while(repo is not null&&!File.Exists(Path.Combine(repo.FullName,"Dougong.slnx")))repo=repo.Parent;
        var directory=Path.Combine(repo!.FullName,"artifacts","evolution",DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-precommit-check-"+Guid.NewGuid().ToString("N")[..8]);Directory.CreateDirectory(directory);
        Console.WriteLine("PRECOMMIT CHECK: "+directory);
        const string initial="public static class Target { public static int Value() => 1; }\n";
        const string valid="public static class Target { public static int Value() => 2; }\n";
        const string invalid="public static class Target { public static int Value() => Missing; }\n";
        const string project="<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><TreatWarningsAsErrors>true</TreatWarningsAsErrors><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally></PropertyGroup></Project>";
        var work=Path.Combine(directory,"workspace");var stage=Path.Combine(directory,"candidate-compile");
        foreach(var path in new[]{work,stage})
        {
            Directory.CreateDirectory(path);await File.WriteAllTextAsync(Path.Combine(path,"Directory.Build.props"),"<Project />",ct);await File.WriteAllTextAsync(Path.Combine(path,"Fixture.csproj"),project,ct);await File.WriteAllTextAsync(Path.Combine(path,"Target.cs"),initial,ct);
            var restore=await Execution.ProcessAsync(path,["restore","Fixture.csproj","--ignore-failed-sources","--nologo"],60,ct);if(restore.ExitCode!=0)throw new IOException("Check fixture restore failed");
        }
        int candidateCalls=0,verifyCalls=0;
        async Task<ProcessResult> Compile(string text,CancellationToken token)
        {candidateCalls++;await File.WriteAllTextAsync(Path.Combine(stage,"Target.cs"),text,token);return await Execution.ProcessAsync(stage,["build","Fixture.csproj","--no-restore","--nologo","-v","quiet"],60,token);}
        var state=new RepairState(work){TargetFile="Target.cs",ProjectFile="Fixture.csproj",AtomicEdits=true,SyntaxGuard=true,TerminalSubmission=true,CandidateCompileDirectory=stage,CompileCandidate=Compile,VerifyPublic=async token=>{verifyCalls++;var result=await Execution.ProcessAsync(work,["build","Fixture.csproj","--no-restore","--nologo","-v","quiet"],60,token);return [new HistoricalCheck("build",result.ExitCode==0,"compiled",result.Output)];}};
        ToolDispatcher Dispatcher(RepairState s)
        {var d=new ToolDispatcher(new ExperimentApprover(),workspace:s.Work);foreach(var tool in new[]{"apply_edits","replace_lines","replace_text","build","verify_examples"})d.Register(new RepairTool(tool,s));return d;}
        var dispatcher=Dispatcher(state);
        async Task<JsonElement> Call(ToolDispatcher d,string tool,object args)
        {var result=await d.DispatchAsync(new(Guid.NewGuid().ToString("N"),tool,JsonSerializer.SerializeToElement(args)),ct);return result.Result?.Content??JsonSerializer.SerializeToElement(new{error="dispatcher-rejected"});}
        string Hash()=>Program.Hash(File.ReadAllText(Path.Combine(work,"Target.cs")));
        var checks=new List<Check>();
        var bad=await Call(dispatcher,"apply_edits",new{source_hash=Hash(),edits=new[]{new{start_line=1,end_line=1,new_text=invalid}}});
        checks.Add(new("semantic-error-rejected-atomically",bad.GetProperty("error").GetString()=="candidate-build-error"&&!bad.GetProperty("written").GetBoolean()&&Hash()==Program.Hash(initial)&&state.Builds==1&&state.Verifications==0&&candidateCalls==1,"Actual CS0103 candidate compile rejected without changing source or verification counter"));
        checks.Add(new("compiler-diagnostics-returned",bad.GetProperty("compilerCodes").EnumerateArray().Any(c=>c.GetString()=="CS0103"),"Compiler diagnostics refer to candidate, not retained source"));
        var syntax=await Call(dispatcher,"replace_text",new{old_text=initial,new_text="public class {"});
        var stale=await Call(dispatcher,"replace_lines",new{source_hash="stale",start_line=1,end_line=1,new_text=valid});
        var overlap=await Call(dispatcher,"apply_edits",new{source_hash=Hash(),edits=new[]{new{start_line=1,end_line=1,new_text=valid},new{start_line=1,end_line=1,new_text=valid}}});
        checks.Add(new("preconditions-use-no-builds",syntax.GetProperty("error").GetString()=="syntax-error"&&stale.GetProperty("error").GetString()=="stale-source-hash"&&overlap.GetProperty("error").GetString()=="overlapping-edit-ranges"&&state.Builds==1&&candidateCalls==1&&Hash()==Program.Hash(initial),"Syntax, stale hash and overlap precede semantic compilation"));
        var good=await Call(dispatcher,"replace_lines",new{source_hash=Hash(),start_line=1,end_line=1,new_text=valid});
        checks.Add(new("valid-candidate-built-before-commit",good.GetProperty("written").GetBoolean()&&good.GetProperty("compilation").GetProperty("status").GetString()=="passed"&&Hash()==Program.Hash(valid)&&state.Builds==2&&candidateCalls==2,"A valid candidate consumes the remaining independent-build slot and commits"));
        var explicitBuild=await Call(dispatcher,"build",new{});
        checks.Add(new("shared-build-pool-enforced",explicitBuild.GetProperty("error").GetString()=="build-budget"&&candidateCalls==2,"Explicit build cannot create extra slots after precommit checks"));
        var fallback=await Call(dispatcher,"replace_text",new{old_text=valid,new_text=invalid});
        checks.Add(new("exhaustion-explicit-syntax-only",fallback.GetProperty("written").GetBoolean()&&fallback.GetProperty("compilation").GetProperty("status").GetString()=="skipped-budget-exhausted"&&Hash()==Program.Hash(invalid)&&candidateCalls==2&&state.Verifications==0,"After two compiles, fallback is explicit and must not claim compilation"));
        await Call(dispatcher,"verify_examples",new{});await Call(dispatcher,"verify_examples",new{});var denied=await Call(dispatcher,"verify_examples",new{});
        checks.Add(new("four-total-compiles-and-two-verifications",candidateCalls==2&&verifyCalls==2&&denied.GetProperty("error").GetString()=="verification-budget","Two shared builds plus two verify builds maximum; failed verifications still count"));
        var controlPath=Path.Combine(directory,"control");Directory.CreateDirectory(controlPath);await File.WriteAllTextAsync(Path.Combine(controlPath,"Target.cs"),initial,ct);
        var control=new RepairState(controlPath){TargetFile="Target.cs",ProjectFile="Fixture.csproj",AtomicEdits=true,SyntaxGuard=true,TerminalSubmission=true};
        var controlResult=await Call(Dispatcher(control),"replace_text",new{old_text=initial,new_text=invalid});
        checks.Add(new("legacy-control-still-syntax-only",controlResult.GetProperty("written").GetBoolean()&&!controlResult.TryGetProperty("compilation",out _)&&control.Builds==0,"Control return shape and no semantic build preserved"));
        var normal=new RepairTool("apply_edits",control);var guarded=new RepairTool("apply_edits",state);
        checks.Add(new("schema-unchanged-execution-declared",normal.Descriptor.InputSchema.GetRawText()==guarded.Descriptor.InputSchema.GetRawText()&&normal.Descriptor.Version=="5"&&guarded.Descriptor.Version=="6"&&(guarded.DescribePermission(JsonSerializer.SerializeToElement(new{})).Access&ToolAccess.Execute)!=0&&guarded.DescribePermission(JsonSerializer.SerializeToElement(new{})).Paths.Contains(stage),"Only tool policy/description/version and necessary execute/staging permission added"));
        foreach(var split in new[]{"validation","final-holdout"})
        {bool rejected=false;try{ValidateWorkflowPlan(split);}catch(InvalidDataException){rejected=true;}checks.Add(new("deny-structural-"+split,rejected,"No provider calls for reserved splits"));}
        checks.Add(new("structural-order-fixed",StructuralArms(1).SequenceEqual(new[]{"current","precommit-build"})&&StructuralArms(2).SequenceEqual(new[]{"precommit-build","current"}),"AB/BA order"));
        async Task<RepairState> Fake(string name,Func<string,CancellationToken,Task<ProcessResult>> compiler)
        {var path=Path.Combine(directory,name);Directory.CreateDirectory(path);await File.WriteAllTextAsync(Path.Combine(path,"Target.cs"),initial,ct);return new RepairState(path){TargetFile="Target.cs",SyntaxGuard=true,AtomicEdits=true,CompileCandidate=compiler};}
        RepairState? racing=null;
        racing=await Fake("race",async(_,token)=>{await File.WriteAllTextAsync(Path.Combine(racing!.Work,"Target.cs"),valid,token);return new ProcessResult(0,"");});
        var race=await Call(Dispatcher(racing),"replace_text",new{old_text=initial,new_text=invalid});
        checks.Add(new("hash-rechecked-after-compile",race.GetProperty("error").GetString()=="stale-source-hash"&&await File.ReadAllTextAsync(Path.Combine(racing.Work,"Target.cs"),ct)==valid,"External changes during compilation cannot be overwritten"));
        using var cancel=new CancellationTokenSource();
        var cancelled=await Fake("cancel",(_,_)=>{cancel.Cancel();return Task.FromCanceled<ProcessResult>(cancel.Token);});bool caught=false;
        try{await new RepairTool("replace_text",cancelled).ExecuteAsync(new("cancel","replace_text",JsonSerializer.SerializeToElement(new{old_text=initial,new_text=valid})),cancel.Token);}catch(OperationCanceledException){caught=true;}
        checks.Add(new("cancelled-compile-never-commits",caught&&cancelled.Builds==1&&await File.ReadAllTextAsync(Path.Combine(cancelled.Work,"Target.cs"),ct)==initial,"Cancelled compile retains live source"));
        var failed=await Fake("io-error",(_,_)=>throw new IOException("fixture"));var infra=await Call(Dispatcher(failed),"replace_text",new{old_text=initial,new_text=valid});
        checks.Add(new("infrastructure-not-scored-as-repair",infra.GetProperty("error").GetString()=="candidate-build-infrastructure-error"&&failed.CompilationInfrastructureFailure is not null&&!CanScoreRepair(true,true,failed.CompilationInfrastructureFailure,null,new SubmissionDecision(true,"test","call","hash"))&&await File.ReadAllTextAsync(Path.Combine(failed.Work,"Target.cs"),ct)==initial,"Guard infrastructure failure prevents scoring and writing"));
        var warning=await Fake("warnings-as-errors",Compile);var warningResult=await Call(Dispatcher(warning),"replace_text",new{old_text=initial,new_text="public sealed class Target(object owner) { }\n"});
        checks.Add(new("warnings-as-errors-preserved",warningResult.GetProperty("error").GetString()=="candidate-build-error"&&warningResult.GetProperty("compilerCodes").EnumerateArray().Any(c=>c.GetString()=="CS9113")&&await File.ReadAllTextAsync(Path.Combine(warning.Work,"Target.cs"),ct)==initial,"Real project warning-as-error blocks unread primary constructor parameters"));
        await SaveAsync(directory,"checks.json",checks,ct);Console.WriteLine($"PRECOMMIT CHECK: {checks.Count(c=>c.Passed)}/{checks.Count}; no provider calls");
        return checks.All(c=>c.Passed)?0:2;
    }
}
