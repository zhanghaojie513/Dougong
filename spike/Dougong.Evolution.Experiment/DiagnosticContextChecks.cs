using System.Text.Json;
using Dougong.Agent;
namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    private static string? DiagnosticCalibrationDirectory;
    internal static async Task<int> CheckDiagnosticContextAsync(CancellationToken ct)
    {
        var repo=new DirectoryInfo(AppContext.BaseDirectory);while(repo is not null&&!File.Exists(Path.Combine(repo.FullName,"Dougong.slnx")))repo=repo.Parent;if(repo is null)throw new IOException("Repository missing");
        var dir=Path.Combine(repo.FullName,"artifacts","evolution",DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-diagnostic-context-check-"+Guid.NewGuid().ToString("N")[..8]);Directory.CreateDirectory(dir);DiagnosticCalibrationDirectory=dir;Console.WriteLine("DIAGNOSTIC CHECK: "+dir);
        var checks=new List<Check>();
        var examples=new[]{("20261209-022121-gate-v3-baseline-e2f1ad36/workspace-gates/repeat-2", "CS7036"),("20261209-023453-gate-feedback-e7a166ca/workspace-gates/repeat-1/isolated","CS0100"),("20261209-023453-gate-feedback-e7a166ca/workspace-gates/repeat-2/isolated","CS0029")};
        foreach(var (relative,code) in examples)
        {
            var original=Path.Combine(repo.FullName,"artifacts","evolution",relative);var work=Path.Combine(dir,code);Directory.CreateDirectory(work);
            var source=await File.ReadAllTextAsync(Path.Combine(original,"handoff","source.cs"),ct);
            var state=new RepairState(work){TargetFile="ToolResourceGate.cs",DiagnosticContext=true,SupportFiles=["IAgentTool.cs"]};
            await File.WriteAllTextAsync(Path.Combine(work,state.TargetFile),source,ct);File.Copy(Path.Combine(original,"sealed-submission","IAgentTool.cs"),Path.Combine(work,"IAgentTool.cs"));
            using var report=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(original,"report.json"),ct));var output=report.RootElement.GetProperty("Checks")[0].GetProperty("Actual").GetString()!;
            var context=JsonSerializer.SerializeToElement(await DiagnosticContextAsync(state,source,output,ct));await SaveAsync(work,"context.json",context,ct);
            checks.Add(new(code+"-exact-snapshot-location",context.GetProperty("status").GetString()=="available"&&context.GetProperty("sourceHash").GetString()==Program.Hash(source)&&context.GetProperty("diagnostics").EnumerateArray().All(d=>d.GetProperty("code").GetString()==code),"Historical failed snapshot pinned to diagnostics"));
            checks.Add(new(code+"-constructor-and-uses",context.GetProperty("symbols").EnumerateArray().Any(s=>s.GetString()==(code=="CS0029"?"CollectIdle":"Releaser"))&&context.GetProperty("snippets").GetArrayLength()>=2,"Related declaration and call identifiers found syntactically"));
            var allAllowed=context.GetProperty("snippets").EnumerateArray().All(s=>s.GetProperty("file").GetString() is "ToolResourceGate.cs" or "IAgentTool.cs");
            checks.Add(new(code+"-bounded-allowed-source",allAllowed&&context.GetProperty("linesReturned").GetInt32()<=100&&context.GetProperty("charactersReturned").GetInt32()<=12000,"No driver or test reads"));
            await File.WriteAllTextAsync(Path.Combine(work,state.TargetFile),source+"\n// external change",ct);
            var stale=JsonSerializer.SerializeToElement(await DiagnosticContextAsync(state,source,output,ct));checks.Add(new(code+"-stale-source",stale.GetProperty("status").GetString()=="stale-source"&&!stale.TryGetProperty("snippets",out _),"Never attach coordinates to another source version"));
        }
        var simple=Path.Combine(dir,"synthetic");Directory.CreateDirectory(simple);var text="class C\r\n{\r\n void M(){ }\r\n}\r\n";await File.WriteAllTextAsync(Path.Combine(simple,"Target.cs"),text,ct);var simpleState=new RepairState(simple){TargetFile="Target.cs"};
        var dedup=JsonSerializer.SerializeToElement(await DiagnosticContextAsync(simpleState,text,"Target.cs(3,7): error CS0100: x\nTarget.cs(3,7): error CS0100: x",ct));checks.Add(new("deduplicates-build-summary",dedup.GetProperty("diagnostics").GetArrayLength()==1,"Repeated compiler summary location returned once"));
        var denied=JsonSerializer.SerializeToElement(await DiagnosticContextAsync(simpleState,text,"Driver.cs(1,1): error CS0100: x\n/secret/Secret.cs(1,1): error CS0100: x\nTarget.cs(999,1): error CS0100: x",ct));checks.Add(new("deny-driver-unknown-and-invalid-lines",denied.GetProperty("snippets").GetArrayLength()==0,"Compiler paths never authorize extra file reads"));
        var contents=dedup.GetProperty("snippets").EnumerateArray().Select(s=>s.GetProperty("content").GetString()).ToArray();checks.Add(new("crlf-numbering",contents.Any(s=>s!.Contains("3:  void M(){ }",StringComparison.Ordinal)),"CRLF line numbering retained"));
        var a=new RepairState(simple){TargetFile="Target.cs",DiagnosticContext=false};var b=new RepairState(simple){TargetFile="Target.cs",DiagnosticContext=true};
        foreach(var name in new[]{"build","verify_examples","read_file","apply_edits"})checks.Add(new("unchanged-descriptor-"+name,JsonSerializer.Serialize(new RepairTool(name,a).Descriptor)==JsonSerializer.Serialize(new RepairTool(name,b).Descriptor),"Only error response context differs"));
        var integration=Path.Combine(dir,"integration");Directory.CreateDirectory(integration);
        File.Copy(Path.Combine(repo.FullName,"artifacts","evolution","20261209-022121-gate-v3-baseline-e2f1ad36","workspace-gates","repeat-2","sealed-submission","Fixture.csproj"),Path.Combine(integration,"Fixture.csproj"));
        await File.WriteAllTextAsync(Path.Combine(integration,"Directory.Build.props"),"<Project />",ct);
        const string bad="class C { void M(){ Missing(); } }";await File.WriteAllTextAsync(Path.Combine(integration,"Target.cs"),bad,ct);
        await Execution.ProcessAsync(integration,["restore","Fixture.csproj","--nologo"],60,ct);
        string compilerOutput="";
        var integratedState=new RepairState(integration){TargetFile="Target.cs",ProjectFile="Fixture.csproj",DiagnosticContext=true,VerifyPublic=_=>Task.FromResult(new[]{new HistoricalCheck("build",false,"compiled",compilerOutput)})};
        var dispatcher=new ToolDispatcher(new ExperimentApprover(),workspace:integration);dispatcher.Register(new RepairTool("build",integratedState));dispatcher.Register(new RepairTool("verify_examples",integratedState));
        async Task<JsonElement> Call(string tool){var result=await dispatcher.DispatchAsync(new(Guid.NewGuid().ToString("N"),tool,JsonSerializer.SerializeToElement(new{})),ct);return result.Result!.Content;}
        var built=await Call("build");compilerOutput=built.GetProperty("Output").GetString()!;
        checks.Add(new("build-response-integration",built.GetProperty("ExitCode").GetInt32()!=0&&built.GetProperty("diagnosticContext").GetProperty("status").GetString()=="available"&&integratedState.Builds==1,"Actual compiler failure adds context within existing build count"));
        var verified=await Call("verify_examples");checks.Add(new("verification-response-integration",verified.GetProperty("Checks").GetArrayLength()==1&&verified.GetProperty("diagnosticContext").GetProperty("sourceHash").GetString()==Program.Hash(bad)&&integratedState.Verifications==1,"Build-check context attached without replacing original checks"));
        checks.Add(new("context-does-not-write-source",await File.ReadAllTextAsync(Path.Combine(integration,"Target.cs"),ct)==bad,"Read-only context collection"));
        await File.WriteAllTextAsync(Path.Combine(integration,"Target.cs"),"class C { static void Main(){} }",ct);var good=await Call("build");checks.Add(new("successful-build-unchanged",good.GetProperty("ExitCode").GetInt32()==0&&!good.TryGetProperty("diagnosticContext",out _),"No context for successful build"));
        var budget=await Call("build");checks.Add(new("build-budget-unchanged",budget.GetProperty("error").GetString()=="build-budget"&&!budget.TryGetProperty("diagnosticContext",out _),"No extra build slots"));
        await SaveAsync(dir,"checks.json",checks,ct);Console.WriteLine($"DIAGNOSTIC CHECK: {checks.Count(c=>c.Passed)}/{checks.Count}; no provider calls");return checks.All(c=>c.Passed)?0:2;
    }
}

internal static partial class HistoricalExperiment
{
    private static async Task FreezeDiagnosticContextAsync(string root,string corpus,string dir,CancellationToken ct)
    {
        var calibration=DiagnosticCalibrationDirectory??throw new InvalidDataException("Calibration required");var bytes=await File.ReadAllBytesAsync(Path.Combine(calibration,"checks.json"),ct);
        using var checks=JsonDocument.Parse(bytes);if(checks.RootElement.EnumerateArray().Any(c=>!c.GetProperty("Passed").GetBoolean()))throw new InvalidDataException("Diagnostic calibration failed");
        await File.WriteAllBytesAsync(Path.Combine(dir,"calibration-checks.json"),bytes,ct);
        await SaveAsync(dir,"diagnostic-plan.json",new{Schema="diagnostic-context-plan.v1",ExpectedTrials=4,Split="development",Repeats=2,Order=new[]{"current","context","context","current"},CalibrationDirectory=calibration,CalibrationHash=ByteHash(bytes),CatalogHash=GateV3CatalogHash,SkillHash=Program.Hash(Skill),ContextPolicy="compiler-code-context.v1",LineLimit=100,CharacterLimit=12000,CommonVerificationAndGrading="v3-aggregate",Retries=false,NewCandidate=false},ct);
        File.Copy(Path.Combine(corpus,"drivers","workspace-gates.cs.txt"),Path.Combine(dir,"driver.cs.txt"));
        File.Copy(Path.Combine(root,"spike","Dougong.Evolution.Experiment","corpus-next","catalog.json"),Path.Combine(dir,"parent-catalog.json"));File.Copy(Path.Combine(root,"spike","Dougong.Evolution.Experiment","corpus","catalog.json"),Path.Combine(dir,"prior-catalog.json"));
        var snapshot=Path.Combine(dir,"runner-snapshot");Directory.CreateDirectory(snapshot);foreach(var f in Directory.GetFiles(AppContext.BaseDirectory).Where(f=>f.EndsWith(".dll",StringComparison.Ordinal)||f.EndsWith(".json",StringComparison.Ordinal)))File.Copy(f,Path.Combine(snapshot,Path.GetFileName(f)));
        var sources=Path.Combine(dir,"experiment-source");Directory.CreateDirectory(sources);var hashes=new Dictionary<string,string>();foreach(var f in Directory.GetFiles(Path.Combine(root,"spike","Dougong.Evolution.Experiment")).Where(f=>f.EndsWith(".cs",StringComparison.Ordinal)||f.EndsWith(".csproj",StringComparison.Ordinal))){File.Copy(f,Path.Combine(sources,Path.GetFileName(f)));hashes.Add(Path.GetFileName(f),ByteHash(await File.ReadAllBytesAsync(f,ct)));}await SaveAsync(sources,"sha256.json",hashes,ct);
    }
}
