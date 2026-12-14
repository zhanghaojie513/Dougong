using System.Text.Json;
namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    private static string? GateFeedbackCalibrationDirectory;
    private const string GateFeedbackCatalogHash="AC74A378A07AC5E74472F3064307A63611398CEFC22222E4A11E4D58FECD20AD";
    private static void ValidateGateFeedbackCatalog(JsonElement catalog,string hash)
    {
        var tasks=catalog.GetProperty("Tasks").EnumerateArray().ToArray();
        if(hash!=GateFeedbackCatalogHash||tasks.Length!=1||tasks[0].GetProperty("Id").GetString()!="workspace-gates"||tasks[0].GetProperty("Split").GetString()!="development")
            throw new InvalidDataException("Frozen development feedback fixture changed");
    }
    private static async Task<HistoricalCheck[]> VerifyGateCasesIndividuallyAsync(string work,CorpusTask task,string split,CancellationToken ct)
    {
        if(task.Id!="workspace-gates"||split is not("public" or "acceptance"))throw new InvalidDataException("Only gate development fixture supports isolated cases");
        var names=split=="public"?task.PublicCases:task.AcceptanceCases;
        var checks=new List<HistoricalCheck>();
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(20));
        foreach(var name in names)
        {
            if(deadline.IsCancellationRequested){ct.ThrowIfCancellationRequested();checks.Add(new(name,false,"contract satisfied","split-time-budget-exhausted"));continue;}
            try
            {
                var result=await Execution.ProcessAsync(work,[Path.Combine(work,"bin","Debug","net11.0","Fixture.dll"),split,name],3,deadline.Token);
                await File.WriteAllTextAsync(Path.Combine(work,split+"-"+name+"-process.txt"),result.Output,ct);
                if(result.ExitCode!=0){checks.Add(new(name,false,"contract satisfied",result.ExitCode==-1?"case-timeout":"execution-exit-"+result.ExitCode));continue;}
                HistoricalCheck[]? parsed=null;
                try{parsed=JsonSerializer.Deserialize<HistoricalCheck[]>(result.Output,Program.Json);}catch(JsonException){}
                checks.Add(parsed is{Length:1}&&parsed[0].Name==name?parsed[0]:new(name,false,"one result for requested case","invalid-case-output"));
            }
            catch(OperationCanceledException)when(!ct.IsCancellationRequested){checks.Add(new(name,false,"contract satisfied","split-time-budget-exhausted"));}
        }
        await File.WriteAllTextAsync(Path.Combine(work,split+"-process.txt"),JsonSerializer.Serialize(checks,Program.Json),ct);
        return checks.ToArray();
    }
    internal static async Task<int> CheckGateFeedbackAsync(CancellationToken ct)
    {
        var repo=new DirectoryInfo(AppContext.BaseDirectory);while(repo is not null&&!File.Exists(Path.Combine(repo.FullName,"Dougong.slnx")))repo=repo.Parent;
        if(repo is null)throw new IOException("Repository missing");
        var corpus=Path.Combine(repo.FullName,"spike","Dougong.Evolution.Experiment","corpus-gates-feedback");
        var bytes=await File.ReadAllBytesAsync(Path.Combine(corpus,"catalog.json"),ct);using var catalog=JsonDocument.Parse(bytes);ValidateGateFeedbackCatalog(catalog.RootElement,ByteHash(bytes));
        var definition=catalog.RootElement.GetProperty("Tasks")[0];var task=await LoadCorpusTaskAsync(repo.FullName,corpus,definition,ct);
        var dir=Path.Combine(repo.FullName,"artifacts","evolution",DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-gate-feedback-check-"+Guid.NewGuid().ToString("N")[..8]);Directory.CreateDirectory(dir);GateFeedbackCalibrationDirectory=dir;Console.WriteLine("GATE FEEDBACK CHECK: "+dir);
        await File.WriteAllBytesAsync(Path.Combine(dir,"catalog.json"),bytes,ct);
        var checks=new List<Check>();
        foreach(var (label,source) in new[]{("before",task.BeforeSource),("fixed",task.FixedSource)})
        foreach(var isolated in new[]{false,true})
        {
            var work=Path.Combine(dir,label+(isolated?"-isolated":"-aggregate"));await PrepareCorpusAsync(work,task,source,ct);
            foreach(var split in new[]{"public","acceptance"})
            {
                var result=await VerifyCorpusAsync(work,task,split,ct,isolated);
                var expected=label=="before"?definition.GetProperty("ExpectedBeforeFailures").GetProperty(split).EnumerateArray().Select(x=>x.GetString()!).ToArray():[];
                checks.Add(new(label+"-"+isolated+"-"+split,result.Where(x=>!x.Passed).Select(x=>x.Name).SequenceEqual(expected),"Identical historical controls"));
            }
        }
        var broken=task.FixedSource.Replace("ArgumentNullException.ThrowIfNull(plan);","ArgumentNullException.ThrowIfNull(plan);\n        if(workspace.EndsWith(\"-serial\",StringComparison.Ordinal)) await Task.Delay(Timeout.Infinite,cancellationToken);",StringComparison.Ordinal);
        if(broken==task.FixedSource)throw new InvalidDataException("Fault injection anchor missing");
        var fault=Path.Combine(dir,"synthetic-hang");await PrepareCorpusAsync(fault,task,broken,ct);
        var recovered=await VerifyCorpusAsync(fault,task,"public",ct,true);
        checks.Add(new("hang-isolated-and-following-case-recovered",recovered.Length==5&&recovered[3].Name=="serial-lease-ownership"&&!recovered[3].Passed&&recovered[3].Actual=="case-timeout"&&recovered[4].Passed,"Timeout named; following case executed"));
        await SaveAsync(dir,"recovered.json",recovered,ct);
        var aggregate=await VerifyCorpusAsync(fault,task,"public",ct);
        checks.Add(new("aggregate-control-loses-case-results",aggregate.Length==1&&aggregate[0].Name=="execution"&&aggregate[0].Actual=="process-timeout","Existing behavior reproduced"));
        bool rejected=false;try{ValidateWorkflowPlan("validation");}catch(InvalidDataException){rejected=true;}
        checks.Add(new("reserved-split-rejected",rejected,"No provider call"));
        var cancelled=Path.Combine(dir,"cancelled");await PrepareCorpusAsync(cancelled,task,task.FixedSource,ct);
        using var stop=new CancellationTokenSource();stop.Cancel();bool propagated=false;try{await VerifyGateCasesIndividuallyAsync(cancelled,task,"public",stop.Token);}catch(OperationCanceledException){propagated=true;}
        checks.Add(new("outer-cancellation-propagates",propagated,"No manufactured case failures for cancelled model run"));
        await SaveAsync(dir,"checks.json",checks,ct);Console.WriteLine($"GATE FEEDBACK CHECK: {checks.Count(c=>c.Passed)}/{checks.Count}; no provider calls");return checks.All(c=>c.Passed)?0:2;
    }
}

internal static partial class HistoricalExperiment
{
    private static async Task FreezeGateFeedbackAsync(string root,string corpus,string dir,CancellationToken ct)
    {
        var calibration=GateFeedbackCalibrationDirectory??throw new InvalidDataException("Calibration must precede model use");
        var checks=await File.ReadAllBytesAsync(Path.Combine(calibration,"checks.json"),ct);
        using var parsed=JsonDocument.Parse(checks);if(parsed.RootElement.GetArrayLength()!=12||parsed.RootElement.EnumerateArray().Any(c=>!c.GetProperty("Passed").GetBoolean()))throw new InvalidDataException("Feedback calibration incomplete");
        await File.WriteAllBytesAsync(Path.Combine(dir,"calibration-checks.json"),checks,ct);
        await SaveAsync(dir,"feedback-plan.json",new{Schema="gate-feedback-plan.v1",ExpectedTrials=4,Split="development",Repeats=2,Arms=new[]{"aggregate","isolated"},Order=new[]{"aggregate","isolated","isolated","aggregate"},PublicSplitDeadlineSeconds=20,IsolatedChildDeadlineSeconds=3,CommonFinalGrading="isolated",CalibrationDirectory=calibration,CalibrationHash=ByteHash(checks),CatalogHash=GateFeedbackCatalogHash,SkillHash=Program.Hash(Skill),OriginalSkill=true,NewCandidate=false,Retries=false},ct);
        File.Copy(Path.Combine(corpus,"drivers","workspace-gates.cs.txt"),Path.Combine(dir,"driver.cs.txt"));
        File.Copy(Path.Combine(root,"spike","Dougong.Evolution.Experiment","corpus-next","catalog.json"),Path.Combine(dir,"parent-catalog.json"));
        File.Copy(Path.Combine(root,"spike","Dougong.Evolution.Experiment","corpus","catalog.json"),Path.Combine(dir,"prior-catalog.json"));
        var binaries=Path.Combine(dir,"runner-snapshot");Directory.CreateDirectory(binaries);
        foreach(var f in Directory.GetFiles(AppContext.BaseDirectory).Where(f=>f.EndsWith(".dll",StringComparison.Ordinal)||f.EndsWith(".json",StringComparison.Ordinal)))File.Copy(f,Path.Combine(binaries,Path.GetFileName(f)));
        var source=Path.Combine(root,"spike","Dougong.Evolution.Experiment");var snapshot=Path.Combine(dir,"experiment-source");Directory.CreateDirectory(snapshot);var hashes=new Dictionary<string,string>();
        foreach(var f in Directory.GetFiles(source).Where(f=>f.EndsWith(".cs",StringComparison.Ordinal)||f.EndsWith(".csproj",StringComparison.Ordinal))){File.Copy(f,Path.Combine(snapshot,Path.GetFileName(f)));hashes.Add(Path.GetFileName(f),ByteHash(await File.ReadAllBytesAsync(f,ct)));}
        await SaveAsync(snapshot,"sha256.json",hashes,ct);
    }
}
