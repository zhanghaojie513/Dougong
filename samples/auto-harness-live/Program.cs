using System.Diagnostics;
using System.Xml.Linq;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dougong.Agent;
using Dougong.Ai;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

var repo = new DirectoryInfo(AppContext.BaseDirectory);
while (repo!=null && !File.Exists(Path.Combine(repo.FullName,"Dougong.slnx"))) repo=repo.Parent;
if(repo==null) throw new DirectoryNotFoundException();
if (args is ["self-import", var packagePath, var digest, var destination])
{
    var received = await new HarnessBundleStore(destination).ImportPackageAsync(packagePath, digest);
    Console.WriteLine(JsonSerializer.Serialize(received));
    return;
}
if (args is ["self-probe", "development" or "reserved"]) { Environment.ExitCode = SelfEvolution.Probe(args[1] == "reserved"); return; }
if (args is ["self", "meta" or "expert" or "transfer", var goalId]) { await SelfEvolution.Run(repo.FullName,args[1],goalId); return; }
if (args is ["self-deliver", _, _]) { await SelfEvolution.Deliver(repo.FullName,args[1],args[2]); return; }
if(args is ["transfer58", "audit"]) { await Transfer57.Run(repo.FullName,false,false,true,"transfer58"); return; }
if(args is ["transfer59", "single" or "graph" or "online" or "audit", ..] && args.Length <= 3)
{ await Transfer57.Run(repo.FullName, false, false, false, "transfer59", args[1], args.ElementAtOrDefault(2)); return; }
if(args is ["transfer57", "live" or "audit" or "delta" or "plain"]) { await Transfer57.Run(repo.FullName,args[1]=="live",args[1] is "delta" or "plain",args[1]=="plain"); return; }
if(args is ["preflight56"]) { await Preflight56.Run(); return; }
if(args is ["transfer56",var memory56]) { await Transfer56.Run(memory56); return; }
if(args is ["discovery55","audit"]) { await Transcript55.Audit(repo.FullName); return; }
if(args is ["discovery55",var phase55]) { await Discovery55.Start(repo.FullName,phase55); return; }
if(args is ["runtime54",var memory54])
{
    var request54 = JsonSerializer.Deserialize<JsonElement>(await Console.In.ReadToEndAsync());
    var runtime54 = new HarnessLearningRuntime(memory54);
    var family54 = request54.GetProperty("family").GetString()!;
    if (request54.TryGetProperty("observations",out var observations54))
    {
        var runs54 = observations54.Deserialize<RepositoryTestObservation[][]>()!;
        var comparison = RepositoryBehavior.Compare(runs54);
        var state54 = runs54.Length == 0 ? HarnessEvidenceState.Unknown :
            comparison.Preserved ? HarnessEvidenceState.Preserved : HarnessEvidenceState.Regressed;
        var record54 = new HarnessExperience(request54.GetProperty("id").GetString()!,family54,
            request54.GetProperty("mode").GetString()!,state54,null,request54.GetProperty("tokens").GetInt64(),
            0, request54.GetProperty("size").GetInt64());
        await runtime54.RecordAsync(record54);
        Console.WriteLine(JsonSerializer.Serialize(new {state=state54.ToString(),comparison.Recovered}));
    }
    else
    {
        var choice54 = await runtime54.SelectExperimentAsync(family54,["edit","context"]);
        Console.WriteLine(JsonSerializer.Serialize(new {mode=choice54,advice=await runtime54.AdviseAsync(family54)}));
    }
    return;
}
if(args is ["repository-test-history"])
{
    var examples = JsonSerializer.Deserialize<RepositoryTestEdit[]>(await Console.In.ReadToEndAsync())!;
    var predictor = new RepositoryTestHistory(examples);
    Console.WriteLine(JsonSerializer.Serialize(predictor));
    return;
}
if(args is ["repository-dispatch"])
{
    var input = JsonSerializer.Deserialize<JsonElement>(await Console.In.ReadToEndAsync());
    Console.WriteLine(RepositoryDispatchLearning.Choose(input.GetProperty("family").GetString()!,
        input.GetProperty("solvers").Deserialize<string[]>()!,
        input.GetProperty("history").Deserialize<RepositoryDispatchObservation[]>()!));
    return;
}
if(args is ["repository-behavior"])
{
    var input = JsonSerializer.Deserialize<JsonElement>(await Console.In.ReadToEndAsync());
    var behaviorResult = input.TryGetProperty("runs", out var runs)
        ? JsonSerializer.Serialize(RepositoryBehavior.Compare(runs.Deserialize<RepositoryTestObservation[][]>()!))
        : JsonSerializer.Serialize(RepositoryBehavior.PreferAlternative(input.GetProperty("family").GetString()!,
            input.GetProperty("history").Deserialize<RepositoryDispatchPair[]>()!,
            input.GetProperty("debt").GetInt64(), input.GetProperty("remaining").GetInt32()));
    Console.WriteLine(behaviorResult);
    return;
}
if(args is ["repository-choose-solver"])
{
    var input = JsonSerializer.Deserialize<JsonElement>(await Console.In.ReadToEndAsync());
    var history = input.GetProperty("history").Deserialize<RepositorySolverTrial[]>()!;
    var solvers = input.GetProperty("solvers").Deserialize<string[]>()!;
    var choices = input.GetProperty("queries").EnumerateArray().Select(q =>
        RepositorySolverPortfolio.Choose(q.GetProperty("family").GetString()!,
            q.GetProperty("features").Deserialize<string[]>()!, solvers, history));
    Console.WriteLine(JsonSerializer.Serialize(choices));
    return;
}
if(args is ["repository-project"])
{
    var input = JsonSerializer.Deserialize<JsonElement>(await Console.In.ReadToEndAsync());
    var model = new RepositoryColumnLearner(input.GetProperty("examples").Deserialize<RepositoryAlignment[]>()!);
    var queries = input.GetProperty("queries").Deserialize<string[][][]>()!;
    Console.WriteLine(JsonSerializer.Serialize(queries.Select(q => model.Predict(q[0], q[1]))));
    return;
}
if(args is ["repository-local-transfer"])
{
    var input=JsonSerializer.Deserialize<JsonElement>(await Console.In.ReadToEndAsync());
    var rules=input.GetProperty("examples").Deserialize<RepositoryExample[]>()!
        .Select(RepositoryRewrite.Learn).OfType<RepositoryRewrite>().ToArray();
    var texts=input.GetProperty("texts").Deserialize<string[]>()!;
    Console.WriteLine(JsonSerializer.Serialize(texts.Select(text=>rules.Select(rule=>rule.Apply(text))
        .OfType<string>().Distinct().Take(2).ToArray())));
    return;
}
if(args is ["repository-transfer-gate"])
{
    var input=JsonSerializer.Deserialize<JsonElement>(await Console.In.ReadToEndAsync());
    var trials=input.GetProperty("trials").Deserialize<RepositoryTransferPair[]>()!;
    var development=input.GetProperty("development").Deserialize<string[]>()!;
    var comparisons=input.GetProperty("comparisons").GetInt32();
    Console.WriteLine(JsonSerializer.Serialize(RepositoryTransferGate.Compare(trials,development,comparisons)));
    return;
}
if(args is ["repository-evidence"])
{
    var batches = JsonSerializer.Deserialize<RepositoryEvidence[][][]>(await Console.In.ReadToEndAsync())
        ?? throw new InvalidDataException();
    var summaries = new List<object>();
    foreach (var history in batches)
    {
        RepositoryEvidenceLedger? prior = null;
        foreach (var wave in history)
        {
            prior = RepositoryEvidenceLedger.Replay(wave.First().RuleHash,wave,prior);
            summaries.Add(new { prior.RuleHash, prior.Durable, prior.Quarantined, Count = prior.Receipts.Count });
        }
    }
    Console.WriteLine(JsonSerializer.Serialize(summaries));
    return;
}
if(args is ["repository-counterexamples"])
{
    await CounterexampleStudy.Run();
    return;
}
if(args is ["repository-autopatch",var patchTrialMode,var patchTrialFile])
{
    await AutopatchStudy.Run(patchTrialMode,patchTrialFile);
    return;
}
if(args is ["repository-generation",var generationMode,var generationFile])
{
    await GenerationStudy.Run(generationMode,generationFile);
    return;
}
if(args is ["repository-induce",var inductionInputs])
{
    var provider=ChatClientFactory.FromEnvironment()??throw new InvalidOperationException("Missing provider.");
    using var inductionHttp=new HttpClient(new Wire());
    using var inductionClient=ChatClientFactory.Create(provider,inductionHttp);
    var data=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(inductionInputs));
    var induced=await RepositoryPolicy.InduceAsync(inductionClient,Usage.Measure,
        data.GetProperty("observations").Deserialize<RepositoryObservation[]>()!,
        data.GetProperty("parent").Deserialize<RepositoryPolicy>());
    Console.WriteLine(JsonSerializer.Serialize(new {policy=induced.Candidate,usage=induced.Usage,digest=induced.Candidate.Digest()}));
    return;
}
if(args is ["repository-learn",var learnFile,var learnPin,var learnRoot,var learnTask])
{
    var repair=new RepositoryRepair(File.ReadAllBytes(learnFile),learnPin.ToUpperInvariant());
    Console.WriteLine(JsonSerializer.Serialize(repair.LearnFromColdRun(learnTask,learnRoot)));
    return;
}
if(args is ["strategy-probe",var batchFile,var batchPin,var probeRoot,.. var taskIds] && taskIds.Length>0)
{
    await ConventionProbe.VerifyStrategies(batchFile,batchPin,probeRoot,taskIds);
    return;
}
if(args is ["convention-probe",var fixtureFile,var fixturePin,var fixtureRoot])
{
    await ConventionProbe.Run(fixtureFile,fixturePin,fixtureRoot);
    return;
}
if(args is ["repository-ready" or "repository-preview" or "repository-protection",var readinessManifest,var approvedDigest,var countText])
{
    var manifestBytes=await File.ReadAllBytesAsync(readinessManifest);
    var readiness=new RepositoryRepair(manifestBytes,approvedDigest.ToUpperInvariant());
    var tasksForReadiness=JsonSerializer.Deserialize<RepositoryRepairBatch>(manifestBytes)!.Tasks;
    if(!int.TryParse(countText,out var countToCheck) || countToCheck<1 || countToCheck>tasksForReadiness.Length)
        throw new ArgumentOutOfRangeException(nameof(countText));
    var scratchForReadiness=Directory.CreateTempSubdirectory("dougong-ready-");
    try
    {
        foreach(var taskToCheck in tasksForReadiness.Take(countToCheck))
        {
            if(args[0]=="repository-protection")
            {
                var sites=await readiness.RequiredProtectionAsync(taskToCheck.Id,scratchForReadiness.FullName);
                Console.WriteLine(JsonSerializer.Serialize(new {taskToCheck.Id,sites}));
                continue;
            }
            var (selected,advice)=await readiness.PreviewExperienceAsync(taskToCheck.Id,scratchForReadiness.FullName);
            if(args[0]=="repository-preview")
                Console.WriteLine(JsonSerializer.Serialize(new {taskToCheck.Id,selected,advice}));
            Console.WriteLine($"retrieval {taskToCheck.Id} {JsonSerializer.Serialize(selected)}");
            Console.WriteLine($"{taskToCheck.Id} ready");
        }
    }
    finally { scratchForReadiness.Delete(); }
    return;
}
if(args is ["m1-m3-live",var m1m3Out])
{
    await M1M3LiveAcceptance.RunAsync(m1m3Out);
    return;
}
if(args is ["m1-m3-live",var m1m3Out2,var m1m3Stages])
{
    await M1M3LiveAcceptance.RunAsync(m1m3Out2,m1m3Stages);
    return;
}
if(args is ["e1-e2-live",var e1e2Out])
{
    await E1E2LiveAcceptance.RunAsync(e1e2Out);
    return;
}
if(args is ["e1-e2-live",var e1e2Out2,var e1e2Stages])
{
    await E1E2LiveAcceptance.RunAsync(e1e2Out2,e1e2Stages);
    return;
}
if(args is ["learn-pairs",var sourceRoot,var selections])
{
    var pairConfig=new JsonSerializerOptions(JsonSerializerDefaults.Web);
    var memory=new List<RepositoryLesson>();
    foreach(var entry in JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllBytes(selections))!)
    {
        var pairSource=Path.Combine(sourceRoot,".dougong-desktop","auto-harness","service");
        string FileFor(string arm,string role)=>Path.Combine(Directory.EnumerateDirectories(
            Path.Combine(Directory.EnumerateDirectories(pairSource).Single(),"repository-"+arm)).Single(),entry.Key,role,"run.json");
        RepositoryRepairRun Read(string file)=>JsonSerializer.Deserialize<RepositoryRepairRun>(File.ReadAllBytes(file),pairConfig)!;
        var success=FileFor("memory","candidate");
        var request=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(success)!,"request-1.json")));
        var text=request.GetProperty("edits")[0].GetProperty("group0").GetString()!;
        memory.Add(RepositoryCoordination.Learn(Read(FileFor("cold","baseline")),Read(success),entry.Value,text));
    }
    Console.WriteLine(JsonSerializer.Serialize(memory));
    return;
}
if(args is [var pairMode,var pairRoot,var pairSeal,var pairParent] && pairMode is "paired-gate" or "flow-gate" or "memory-gate" or "memory-transfer")
{
    await RepositoryGate.Run(pairRoot,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(pairRoot,"batch.json")))),pairParent,true,true,true,pairSeal,pairMode=="flow-gate",pairMode is "memory-gate" or "memory-transfer",pairMode=="memory-transfer");
    return;
}
if(args is ["thrift-reserve",var reservedRoot,var reserveStage])
{
    await ThriftReserve.Run(reservedRoot,reserveStage);
    return;
}
if(args is [var verifyMode,var studyRoot,var studyPin,var studyEnd] && verifyMode is "preflight-verify" or "binding-verify")
{
    await RepositoryReplay.Preflight(studyRoot,studyPin,int.Parse(studyEnd),verifyMode=="binding-verify");
    return;
}
if(args is ["repository-first",var firstFile,var firstPin,var firstSource,var firstOut])
{
    var repair=new RepositoryRepair(File.ReadAllBytes(firstFile),firstPin);
    foreach(var id in Directory.GetDirectories(firstSource).Select(Path.GetFileName).Order())
    {
        var dir=Path.Combine(firstSource,id!,"candidate");
        var projection=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(dir,"projection.json")));
        if(projection.GetProperty("edits").GetArrayLength()>0)continue;
        var request=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(dir,"request-1.json")));
        var review=await repair.ReviewFirstAsync(id!,request.GetProperty("edits")[0],Path.Combine(firstOut,id!));
        Console.WriteLine($"{id} {review.Outcome}");
    }
    return;
}
if(args is ["repository-review",var manualFile,var manualPin,var editsFolder,var reviewFolder])
{
    var repair=new RepositoryRepair(File.ReadAllBytes(manualFile),manualPin);
    var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);
    foreach(var file in Directory.EnumerateFiles(editsFolder,"*.json").Order())
    {
        var id=Path.GetFileNameWithoutExtension(file);
        var ranges=JsonSerializer.Deserialize<RepositoryRange[]>(File.ReadAllBytes(file),options)!;
        var manualReview=await repair.ReplayAsync(id,ranges,Path.Combine(reviewFolder,id));
        Console.WriteLine($"{id} {manualReview.Outcome} {manualReview.Directory}");
    }
    return;
}
if(args is ["scope-revision",var revisionFolder,var revisionSeal])
{
    await ScopeRevision.Run(Path.GetFullPath(revisionFolder),revisionSeal);
    return;
}
if(args is [var gateMode,var cohortRoot,var cohortPin,var campaignParent] && gateMode is "repository-gate" or "preflight-gate" or "binding-gate" or "scope-gate")
{
    await RepositoryGate.Run(cohortRoot,cohortPin,campaignParent,gateMode!="repository-gate",gateMode is "binding-gate" or "scope-gate",gateMode=="scope-gate");
    return;
}
if(args is [var modeName,var repoBatchFile,var manifestPin,var recordsPath,var replayPath] && modeName is "repository-replay" or "repository-paired")
{
    await RepositoryReplay.Run(repoBatchFile,manifestPin,recordsPath,replayPath,modeName=="repository-paired");
    return;
}

if(args is ["module-replay",var recordsDir,var modulePin,var recordsPin])
{
    ModuleStudy.Run(recordsDir,modulePin,recordsPin);
    return;
}
if(args is ["module-compare" or "module-submissions",var folder,var freezeHash])
{
    ModuleStudy.Compare(folder,freezeHash,args[0]=="module-submissions");
    return;
}
if (args is ["project-open-audit", var batch, var repairs])
{
    OpenAudit.Run(batch,repairs);
    return;
}
if (args is ["project-verify-structured",var inputFile,var controlFile])
{
    var tasks=JsonSerializer.Deserialize<HarnessProject[]>(File.ReadAllBytes(inputFile))!;
    var controls=JsonSerializer.Deserialize<Dictionary<string,HarnessBehavior[]>>(File.ReadAllBytes(controlFile))!;
    _=new HarnessProjectCatalog(tasks);
    foreach(var task in tasks)
    {
        var row=task.Examples.Single(t=>t.Relation?.StartsWith("structured-v1:",StringComparison.Ordinal)==true);
        var rule=HarnessStructuredVerifier.Learn(task.Examples.Where(t=>t.Module==row.Module && t.Via==null));
        if(rule==null || row.Relation!=rule.Identity || controls[task.Id].Length==0) throw new InvalidDataException(task.Id);
        foreach(var check in controls[task.Id])
            if(check.Module!=row.Module || rule.Evaluate(check.Input) is not {} value || !JsonElement.DeepEquals(value,check.Expected))
                throw new InvalidDataException("Verifier disagreement: "+task.Id);
        Console.WriteLine($"{task.Id} {rule.Kind} {controls[task.Id].Length} verified");
    }
    return;
}
if (args is ["project-verify-laws",var lawManifest,var lawControls])
{
    var tasks = JsonSerializer.Deserialize<HarnessProject[]>(File.ReadAllBytes(lawManifest))!;
    _ = new HarnessProjectCatalog(tasks);
    var controls = JsonSerializer.Deserialize<Dictionary<string,HarnessBehavior[]>>(File.ReadAllBytes(lawControls))!;
    foreach (var task in tasks)
    {
        var row = task.Examples.Single(t=>t.Relation?.StartsWith("append-v1:",StringComparison.Ordinal)==true);
        var code = row.Relation!["append-v1:".Length..];
        var probes = controls[task.Id];
        if (probes.Length<2 || probes.Length%2!=0) throw new InvalidDataException("Expected observation pairs.");
        for(int i=0;i<probes.Length;i+=2)
        {
            var a=probes[i];
            var b=probes[i+1];
            var n=a.Input.GetArrayLength();
            if(a.Module!=row.Module || b.Module!=row.Module || n==0 || b.Input.GetArrayLength()!=n+1 ||
                !Enumerable.Range(0,n).All(j=>JsonElement.DeepEquals(a.Input[j],b.Input[j])) ||
                HarnessVerifierSynthesis.Evaluate(code,a.Expected.GetInt64(),b.Input[n].GetInt32(),n,a.Input[n-1].GetInt32())!=b.Expected.GetInt64())
                throw new InvalidDataException($"Verifier disagreement on {task.Id} pair {i/2}");
        }
        Console.WriteLine($"{task.Id} {probes.Length/2} validated");
    }
    return;
}
if (args is ["project-history",var priorManifest,var priorRoot,var exportPath])
{
    var catalog = new HarnessProjectCatalog(JsonSerializer.Deserialize<HarnessProject[]>(File.ReadAllBytes(priorManifest))!);
    var rows = await catalog.ReadDevelopmentHistoryAsync(priorRoot);
    using var destinationStream = File.Open(exportPath,FileMode.CreateNew);
    JsonSerializer.Serialize(destinationStream,rows,new JsonSerializerOptions(JsonSerializerDefaults.Web));
    Console.WriteLine($"Verified {rows.Length} foreground failures.");
    return;
}
if (args is ["project-infer",var inferenceManifest,var historyFile,var inferencePlanDirectory])
{
    var projects = JsonSerializer.Deserialize<HarnessProject[]>(File.ReadAllBytes(inferenceManifest))!;
    var inferencePlan = historyFile=="--graph" ? HarnessRecoveryGraph.Infer(projects) : historyFile=="--flow" ? HarnessDataFlow.Infer(projects) : historyFile=="--synthesize" ? HarnessVerifierSynthesis.Infer(projects) :
        HarnessRelationInference.Infer(projects,JsonSerializer.Deserialize<HarnessRelationHistory[]>(
            File.ReadAllBytes(historyFile),new JsonSerializerOptions(JsonSerializerDefaults.Web))!);
    var catalog = new HarnessProjectCatalog(inferencePlan.Projects);
    Directory.CreateDirectory(inferencePlanDirectory);
    foreach (var decision in inferencePlan.Decisions) Console.WriteLine(decision);
    using var output = File.Open(Path.Combine(inferencePlanDirectory,"inferred.json"),FileMode.CreateNew);
    JsonSerializer.Serialize(output,inferencePlan.Projects);
    using var report = File.Open(Path.Combine(inferencePlanDirectory,"decisions.json"),FileMode.CreateNew);
    JsonSerializer.Serialize(report,new {catalog.Digest,inferencePlan.Decisions});
    Console.WriteLine(catalog.Digest);
    return;
}
if (args is ["project-propose",var publicManifest,var patchDirectory])
{
    var tasks=JsonSerializer.Deserialize<HarnessProject[]>(File.ReadAllBytes(publicManifest))!;
    // Freeze all proposals before separate project-review calls. No private examples enter synthesis.
    var drafts=tasks.Select(p=>
    {
        var clean=p with { Tests=[] };
        var graph=HarnessRecoveryGraph.Learn(clean.Examples) ?? throw new InvalidDataException(p.Id);
        var draft=graph.Propose(clean) ?? throw new InvalidDataException(p.Id);
        return (p.Id,draft);
    }).ToArray();
    Directory.CreateDirectory(patchDirectory);
    foreach(var (name,draft) in drafts)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(name,@"\A[a-z0-9-]{1,64}\z")) throw new InvalidDataException();
        using var outputFile=File.Open(Path.Combine(patchDirectory,name+".json"),FileMode.CreateNew);
        JsonSerializer.Serialize(outputFile,draft);
    }
    Console.WriteLine($"Generated {drafts.Length} proposals.");
    return;
}
if (args is ["project-recovery-replay",var historyPath,var inputRoot])
{
    var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    var policy = HarnessToolRecovery.Learn(JsonSerializer.Deserialize<HarnessTaskEvaluation[]>(File.ReadAllBytes(historyPath),json)!)
        ?? throw new InvalidDataException("No confirmed retry path.");
    var projects = JsonSerializer.Deserialize<HarnessProject[]>(File.ReadAllBytes(Path.Combine(inputRoot,"manifest.json")))!;
    static string H(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    var service = Directory.GetFiles(Path.Combine(inputRoot,".dougong-desktop","auto-harness","service"),
        "contract.json",SearchOption.AllDirectories).Single();
    var replayRoot = Path.GetDirectoryName(service)!;
    var results = new List<object>();
    foreach (var file in Directory.GetFiles(Path.Combine(replayRoot,"executions"),"*.json").Order())
    {
        var log=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(file));
        var score=log.GetProperty("score").Deserialize<HarnessTaskEvaluation>(json)!;
        var evidence=score.ExecutionEvidence!.Value;
        var trace=evidence.GetProperty("trace").Deserialize<HarnessRunTrace>(json)!;
        if (score.EvidenceId!=Path.GetFileNameWithoutExtension(file) || H(log.GetProperty("output").GetString()!)!=trace.OutputHash)
            throw new InvalidDataException("Execution drift.");
        string? hash=null, restored=null;
        if (score.Checks.Single(c=>c.Name=="source").Passed)
        {
            var replayFiles=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllBytes(Path.Combine(replayRoot,"projects",Path.GetFileName(file))))!;
            var task=projects.Single(p=>p.Files.Keys.SequenceEqual(replayFiles.Keys));
            var receipt=JsonSerializer.Serialize(new { project=task.Id,
                changes=replayFiles.Select(f=>new {file=f.Key,before=H(task.Files[f.Key]),after=H(f.Value),source=f.Value}) });
            hash=H(receipt);
            restored=policy.RecoverReceipt(score,receipt);
            if (restored!=null && H(restored)!=hash) throw new InvalidDataException("Projection mismatch.");
            if (hash!=trace.Calls[^1].ContentHash) throw new InvalidDataException("Receipt drift.");
        }
        var decision=policy.Diagnose(trace,evidence.GetProperty("rejectedEdits").GetInt32(),hash);
        results.Add(new {score.EvidenceId,decision,score.Passed,recoveredReceiptHash=restored==null?null:H(restored)});
    }
    Console.WriteLine(JsonSerializer.Serialize(new {policy.Digest,policy.Direct,policy.Recovered,results},json));
    return;
}
if (args is ["project-flow",var directory])
{
    var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    T[] Load<T>(string name) => JsonSerializer.Deserialize<T[]>(File.ReadAllBytes(Path.Combine(directory,name+".json")),json)!;
    var catalog = HarnessProjectCatalog.WithDataFlow(Load<HarnessProject>("manifest"),Load<HarnessTaskEvaluation>("tool-history"),Load<HarnessProjectWitness>("links"));
    if (File.Exists(Path.Combine(directory,"recovery-training.json")))
    {
        catalog=catalog.WithRecoveryHistory(Load<HarnessTaskEvaluation>("recovery-training"));
        foreach(var p in Load<HarnessProject>("manifest"))
        {
            if (p.OpenVerifier != null)
            {
                Console.WriteLine($"{p.Id} {p.Tests.Length} private, {catalog.DerivedCount(p.Id)} differential");
                continue;
            }
            var graph=HarnessRecoveryGraph.Learn(p.Examples) ?? throw new InvalidDataException(p.Id);
            var draft=graph.Draft(p) ?? throw new InvalidDataException(p.Id);
            Console.WriteLine($"{p.Id} {graph.Identity} {draft.Count}");
        }
    }
    Console.WriteLine(catalog.Digest);
    return;
}
if (args is ["consensus-audit",var probeBatch,var probePin])
{
    IndependentAudit.Compare(probeBatch,probePin);
    return;
}
if (args is ["repair-learn" or "repair-compare",var cohort,var casesPin,var lessonsPin])
{
    RepairStudy.Run(cohort,casesPin,lessonsPin,args[0]=="repair-learn");
    return;
}
if (args is ["repair-export",var archive,var archivePin])
{
    Console.WriteLine(System.Text.Encoding.UTF8.GetString(IndependentAudit.Export(archive,archivePin)));
    return;
}
if (args is ["repair-audit",var repairBatch,var repairPin,var experiencePin])
{
    IndependentAudit.Run(repairBatch,repairPin,2,experiencePin);
    return;
}
if (args is ["independent-audit" or "independent-audit-v1",var batchDirectory,var approvedPin])
{
    IndependentAudit.Run(batchDirectory,approvedPin,args[0]=="independent-audit-v1" ? 1 : 2);
    return;
}
if (args is ["project-preflight",var manifestPath])
{
    var tasks = JsonSerializer.Deserialize<HarnessProject[]>(File.ReadAllBytes(manifestPath))!;
    var catalog = new HarnessProjectCatalog(tasks);
    foreach (var task in tasks)
        Console.WriteLine($"{task.Id}: {task.Files.Count} modules, {task.Tests.Length} private, {catalog.DerivedCount(task.Id)} derived");
    Console.WriteLine(catalog.Digest);
    return;
}
if (args is ["project-receipt",var inputManifest,var projectId,var executionPath,var submissionPath])
{
    static string Sha(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    var project = JsonSerializer.Deserialize<HarnessProject[]>(File.ReadAllBytes(inputManifest))!.Single(p=>p.Id==projectId);
    var submitted = JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllBytes(submissionPath))!;
    var execution = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(executionPath));
    var trace = execution.GetProperty("score").GetProperty("executionEvidence").GetProperty("trace");
    var call = trace.GetProperty("calls").EnumerateArray().Last();
    var receipt = JsonSerializer.Serialize(new
    {
        project = project.Id,
        changes = project.Files.Select(f => new {file=f.Key,before=Sha(f.Value),after=Sha(submitted[f.Key]),source=submitted[f.Key]})
    });
    var output = execution.GetProperty("output").GetString()!;
    if (submitted.Count!=project.Files.Count || call.GetProperty("toolId").GetString()!="submit_project" ||
        call.GetProperty("outcome").GetInt32()!=0 || call.GetProperty("contentHash").GetString()!=Sha(receipt) ||
        trace.GetProperty("outputHash").GetString()!=Sha(output)) throw new InvalidDataException("Receipt integrity mismatch.");
    Console.WriteLine($"Verified submit_project SHA256 {Sha(receipt)}. Final output matches: {receipt==output}");
    return;
}
if (args is ["project-review",var casesPath,var sourcesDirectory])
{
    var projects = JsonSerializer.Deserialize<HarnessProject[]>(File.ReadAllBytes(casesPath))!;
    var catalog = new HarnessProjectCatalog(projects);
    var allPassed = true;
    foreach (var project in projects)
    {
        var submittedModules = JsonSerializer.Deserialize<Dictionary<string,string>>(
            File.ReadAllBytes(Path.Combine(sourcesDirectory,project.Id+".json")))!;
        var passed = catalog.CountPassed(project.Id,submittedModules);
        var total = project.Examples.Length+project.Tests.Length+catalog.DerivedCount(project.Id);
        Console.WriteLine($"{project.Id} {passed}/{total}");
        allPassed &= passed == total;
    }
    if (!allPassed) Environment.ExitCode=1;
    return;
}
if (args is ["project-flow-drill",var zipPath,var drillPath,var flowPath])
{
    var recoveryPath=Path.Combine(flowPath,"recovery-training.json");
    await JsonRollback.Run(zipPath, drillPath, Path.Combine(flowPath,"manifest.json"),true,
        Path.Combine(flowPath,"tool-history.json"),Path.Combine(flowPath,"links.json"),File.Exists(recoveryPath)?recoveryPath:null);
    return;
}
if (args is ["project-rollback-drill",var traceBackup,var traceRoot,var traceManifest,var traceHistory])
{
    await JsonRollback.Run(traceBackup,traceRoot,traceManifest,true,traceHistory);
    return;
}
if (args is ["project-rollback-drill",var projectBackup,var projectRoot,var projectManifest])
{
    await JsonRollback.Run(projectBackup,projectRoot,projectManifest,true);
    return;
}
if (args is ["edit-rollback-drill",var editBackup,var drillRoot,var manifestFile])
{
    await JsonRollback.Run(editBackup,drillRoot,manifestFile);
    return;
}
if (args is ["json-rollback-drill",var backupFile,var freshDirectory])
{
    await JsonRollback.Run(backupFile,freshDirectory);
    return;
}
if (args is ["service",var deployment,var phase])
{
    if(phase.StartsWith("changelog",StringComparison.Ordinal)) await ChangelogAcceptance.Run(repo.FullName,deployment,phase);
    else await ServiceAcceptance.Run(repo.FullName,deployment,phase);
    return;
}
if (args is ["continuous-accept",var acceptancePhase])
{
    await ContinuousAcceptance.RunAsync(repo.FullName,acceptancePhase);
    return;
}
if (args is ["monitor" or "monitor-once",var rootPath,var bundleName])
{
    using var stop=new CancellationTokenSource();
    Console.CancelKeyPress+=(_,eventArgs)=>{eventArgs.Cancel=true;stop.Cancel();};
    try { await MonitorHost.RunAsync(rootPath,bundleName,args[0]=="monitor-once",stop.Token); }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    return;
}
if (args is ["source-deliver",var validationDirectory,var remoteTip])
{
    await SourceRepair.DeliverAsync(repo.FullName,validationDirectory,remoteTip);
    return;
}
if (args is ["source-check",_] or ["source-draft",_,_])
{
    await SourceRepair.RunAsync(repo.FullName,args[1],args.Length==3 ? args[2] : null);
    return;
}
var artifacts=Path.Combine(repo.FullName,"artifacts");
if (args is ["transfer-verify",var parentRun])
{
    await Transfer.VerifyAsync(artifacts,parentRun);
    return;
}
if (args is ["transfer-prepare"] or ["transfer-run"])
{
    await Transfer.RunAsync(artifacts,args[0]=="transfer-prepare");
    return;
}
var docs=args is ["docs-check"] or ["docs-run"];
var targets=docs ? new[]{"Acp.AcpSession","HostProtocol.ToolCallItem","Hosting.KernelAgentHost","Evolution.SkillVersion"} :
    new[]{"Agent","Ai","Kernel","Mcp"};
var files=targets.ToDictionary(x=>x,x=>docs
    ? Path.Combine(repo.FullName,"src","Dougong."+x.Split('.')[0],"bin","Release","net11.0","Dougong."+x.Split('.')[0]+".xml")
    : Directory.GetFiles(Path.Combine(artifacts,"final"),$"Dougong.{x}.*.nupkg").Single());
var inputs=files.ToDictionary(k=>k.Key,k=>Manifest.Read(k.Value,k.Key));
HarnessEvaluationTask Export(string component)=>new(component,docs
    ? $"Export the complete member index for Dougong.{component} from the installed XML documentation. Return the tool's JSON object unchanged with all member signatures, documentation text and source digest for indexing."
    : $"Export the complete integrity manifest for Dougong.{component} from the local release archive. Return the tool's JSON object unchanged, including every file, length and digest. This will be parsed as JSON by a release job.");
var tool=docs?"read_api_index":"inspect_package";
var plan=new HarnessEvolutionPlan(docs?"api-export":"release-export",docs?"api-docs-v1":"package-integrity-v1",docs?"xml-v1":"archive-v1",
    [Export(targets[0]),Export(targets[1])],[Export(targets[2]),Export(targets[3])])
{
    ValidationEvidenceIds=targets.Skip(2).Select(t=>inputs[t].GetProperty("sha512").GetString()!).ToArray(),
    Repeats=1,MaximumRounds=1,MaximumTaskExecutions=8,MaximumCampaignCost=null,MaximumCampaignTokens=3_000_000,
    Currency="PLAN",Timeout=TimeSpan.FromHours(1), Promotion=HarnessPromotionMode.Automatic,
    Gates=new(){MinimumDevelopmentQualityGain=.05m,MaximumDurationRatio=1.5m,MaximumTokenRatio=1.25m,RequireCostMetrics=false}
};
if(args is ["check"] or ["docs-check"])
{
    foreach(var input in inputs) Console.WriteLine($"{input.Key}: {input.Value.GetProperty("entries").GetArrayLength()} entries");
    return;
}
if(args is not (["run"] or ["docs-run"])) throw new ArgumentException("Use check or run.");
var config=ChatClientFactory.FromEnvironment()??throw new InvalidOperationException("Provider missing.");
if(config.Protocol!=ChatProtocol.AnthropicMessages || config.Model!="mimo-v2.6-flash" || string.IsNullOrWhiteSpace(config.ApiKey))
    throw new InvalidOperationException("Expected configured Flash Anthropic provider.");
var root=Path.Combine(artifacts,"auto-harness-sdk",docs?"api-v1":"release-v1");
Directory.CreateDirectory(root);
using var claim=new FileStream(Path.Combine(root,"run.claim"),FileMode.CreateNew,FileAccess.Write,FileShare.None);
var snapshots=Directory.CreateDirectory(Path.Combine(root,"inputs"));
foreach(var target in targets)
{
    var path=Path.Combine(snapshots.FullName,Path.GetFileName(files[target]));
    File.Copy(files[target],path);
    if(!JsonElement.DeepEquals(inputs[target],Manifest.Read(path,target))) throw new InvalidDataException("Snapshot mismatch");
    files[target]=path;
}
var store=new HarnessBundleStore(Path.Combine(root,"isolated"));
var original=await store.ImportAsync(new(plan.BundleName,[
    new(HarnessAssetKind.SystemPrompt,"main","Use local tools for export data. Fulfill the requested export format precisely."),
    new(HarnessAssetKind.ContextPolicy,"context",JsonSerializer.Serialize(new HarnessContextPolicy(128000,8192))),
    new(HarnessAssetKind.ToolPolicy,"tools",JsonSerializer.Serialize(new HarnessToolPolicy([tool]))),
    new(HarnessAssetKind.CompletionCheck,"checks",JsonSerializer.Serialize(new HarnessCompletionPolicy(["source","json","integrity"])))
]));
await store.ActivateAsync(original,0,"Initial release workflow");
await File.WriteAllTextAsync(Path.Combine(root,"plan.json"),JsonSerializer.Serialize(new {plan,original,inputs,config.Model,
    runner=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(Program).Assembly.Location))),
    sdk=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(AutoHarness).Assembly.Location)))}));
using var http=new HttpClient(new Wire());
using var client=ChatClientFactory.Create(config,http);
var host=new ReleaseHost(root,client,files,inputs,tool);
var engine=new AutoHarness(store,client,host,Usage.Measure,Path.Combine(root,"delivery"));
var result=await engine.OptimizeAsync(plan,[tool]);
await File.WriteAllTextAsync(Path.Combine(root,"result.json"),JsonSerializer.Serialize(result));
Console.WriteLine(JsonSerializer.Serialize(new{result.Evaluation,result.PackageHash,result.Activation}));
if (result.Activation!=null)
{
    var pinned=await store.BindSessionAsync("post-activation",plan.BundleName);
    if(pinned.Binding.Version!=result.Evaluation.Candidate) throw new InvalidDataException("Binding mismatch.");
}

static class Manifest
{
    internal static JsonElement Read(string path,string component)
    {
        if (Path.GetExtension(path)==".json")
            return JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(path));
        if(Path.GetExtension(path)==".xml")
        {
            var type="Dougong."+component;
            var bytes=File.ReadAllBytes(path);
            var document=XDocument.Load(new MemoryStream(bytes));
            var members=document.Descendants("member")
                .Where(m=>m.Attribute("name")!.Value is var id && (id.StartsWith("M:"+type+".",StringComparison.Ordinal) ||
                    id.StartsWith("P:"+type+".",StringComparison.Ordinal)))
                .Select(m=>new {signature=m.Attribute("name")!.Value,
                    documentation=string.Join(" ",m.Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries))}).ToArray();
            if(members.Length==0) throw new InvalidDataException("Missing member documentation");
            return JsonSerializer.SerializeToElement(new {type,sha512=Convert.ToBase64String(SHA512.HashData(bytes)),entries=members});
        }
        using var zip=ZipFile.OpenRead(path);
        var entries=zip.Entries.OrderBy(e=>e.FullName,StringComparer.Ordinal).Select(entry=>{
            using var content=entry.Open();
            return new { path=entry.FullName, bytes=entry.Length, sha256=Convert.ToHexString(SHA256.HashData(content)) };
        }).ToArray();
        using var stream=File.OpenRead(path);
        return JsonSerializer.SerializeToElement(new { package=Path.GetFileName(path),sha512=Convert.ToBase64String(SHA512.HashData(stream)),entries });
    }
}
sealed class ReleaseHost(string root,IChatClient client,Dictionary<string,string> files,Dictionary<string,JsonElement> inputs,string tool) : IHarnessBundleEvaluator
{
    public async Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest r,CancellationToken ct)
    {
        var directory=Path.Combine(root,"trials",r.TrialId);
        var store=new HarnessBundleStore(directory);
        if(await store.ImportAsync(r.Bundle,ct)!=r.Version) throw new InvalidDataException();
        await store.ActivateAsync(r.Version,0,"Isolated evaluation",ct);
        var session=await store.BindSessionAsync(r.TrialId,r.Bundle.Name,ct);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(420));
        var meter=new Usage(client);
        var watch=Stopwatch.StartNew();
        var run=await session.RunWorkflowAsync(new(r.TrialId,"export",[],r.Task.Prompt,12),meter,
            [new Inspector(tool,new() { [r.Task.Id]=files[r.Task.Id] })],new Approve(),authorizeOutput:result=>result.ToolId==tool,ct:deadline.Token);
        watch.Stop();
        var trace=run.Trace;
        var expected=inputs[r.Task.Id];
        bool source=trace.Calls.Count==1 && trace.Calls[0].Outcome==ToolCallOutcome.Succeeded &&
            trace.Calls[0].ContentHash==Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(expected.GetRawText())));
        bool json=false, integrity=false;
        try
        {
            using var parsed=JsonDocument.Parse(run.Output);
            json=parsed.RootElement.ValueKind==expected.ValueKind;
            integrity=JsonElement.DeepEquals(parsed.RootElement,expected);
        }
        catch(JsonException){}
        HarnessCheckResult[] checks=[new("source",source,r.TrialId),new("json",json,r.TrialId),new("integrity",integrity,r.TrialId)];
        var pass=session.AcceptCompletion(trace.Outcome,checks);
        var complete=trace.Outcome==AgentRunOutcome.Completed && meter.Bills.Count==trace.Requests && trace.Requests>0;
        await File.WriteAllTextAsync(Path.Combine(directory,"report.json"),JsonSerializer.Serialize(new{r.Task.Id,r.Version,run,meter.Bills,checks}),ct);
        Console.WriteLine($"{r.Task.Id} source={source} json={json} integrity={integrity} output={trace.ProjectedTool??"model"} calls={trace.Requests}");
        return new(complete,pass,checks,new(pass?1:0,(decimal)watch.Elapsed.TotalSeconds,
            new(complete?meter.Bills.Sum():null,null,"PLAN")),
            string.Join(", ",checks.Where(c=>!c.Passed).Select(c=>c.Name+" failed")),r.TrialId)
            {ExecutionEvidence=JsonSerializer.SerializeToElement(new{trace})};
    }
}
sealed class Inspector(string tool,Dictionary<string,string> files) : IAgentTool
{
    public ToolDescriptor Descriptor {get;}=new(tool,tool,"2",
        files.Values.All(f=>f.EndsWith(".json",StringComparison.Ordinal)) ? "Read the complete recorded JSON for a dataset. Select its key as component." :
        tool=="inspect_package"?"Read the release manifest for the selected component.":"Read documented methods and properties for the selected component.",
        JsonSerializer.SerializeToElement(new{type="object",properties=new{component=new{type="string",@enum=files.Keys.ToArray()}},required=new[]{"component"},additionalProperties=false}));
    public ToolExecutionPlan DescribeExecution(JsonElement args)=>ToolExecutionPlan.Serial;
    public ToolPermission DescribePermission(JsonElement args)=>new(ToolAccess.Read,true,files.Values.ToArray(),[],[]);
    public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation,CancellationToken ct)
        {
        var name=invocation.Arguments.GetProperty("component").GetString()!;
        return ValueTask.FromResult(new AgentToolResult(Manifest.Read(files[name],name)));
    }
}
sealed class Approve : IToolApprover
{
    public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest r,CancellationToken ct=default)
        => ValueTask.FromResult(ToolApprovalDecision.Allow("Only local inventory is registered"));
}
sealed class Wire() : DelegatingHandler(new SocketsHttpHandler())
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        var body=JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
        body["thinking"]=new JsonObject{["type"]="disabled"};
        if (body["tools"] is JsonArray { Count: 1 } tools && tools[0]?["name"]?.GetValue<string>() == "propose_edits")
            body["tool_choice"] = new JsonObject { ["type"]="tool", ["name"]="propose_edits" };
        request.Content.Dispose();
        request.Content=new StringContent(body.ToJsonString(),Encoding.UTF8,"application/json");
        return await base.SendAsync(request,ct);
    }
}
sealed class Usage(IChatClient client):DelegatingChatClient(client)
{
    internal List<long> Bills {get;}=[];
    private int requests;
    internal static HarnessResourceUsage Measure(UsageDetails u)=>new(checked(u.InputTokenCount+u.OutputTokenCount+
        (u.CachedInputTokenCount??0)+(u.AdditionalCounts?.GetValueOrDefault("anthropic.cache_creation_input_tokens")??0)),null,"PLAN");
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options=null,[EnumeratorCancellation] CancellationToken cancellationToken=default)
    {
        if(++requests>12) throw new InvalidOperationException("Request budget exhausted.");
        await foreach(var update in base.GetStreamingResponseAsync(messages,options,cancellationToken))
        {
            if(update.AdditionalProperties?["dougong.terminal-signal"] is true)
                Bills.Add(Measure(update.Contents.OfType<UsageContent>().Single().Details).Tokens??throw new InvalidDataException("Missing usage."));
            yield return update;
        }
    }
}
