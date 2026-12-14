using System.Globalization;
using System.Text.Json;
using Dougong.Agent;
using Dougong.Ai;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private const string CompileFirstWorkflowVersion = "budget-reminder.compile-first.v1";
    private const string CurrentVerificationAdvice = "verify_examples already builds. Fix actual diagnostics; syntax validity or build success is not behavioral success.";
    private const string CompileFirstAdvice = "After editing, prefer the existing independent build tool first while its original two-call budget permits. Correct reported compiler diagnostics and use remaining build slots before spending verify_examples. Once compilation is clean (or independent build slots are exhausted), run verify_examples for behavioral feedback. Build success is not behavioral success. Reserve a request for explicit submission and respect all existing limits.";
    private static string CompileFirstWorkflowPolicy => TerminalWorkflowPolicy.Replace(CurrentVerificationAdvice, CompileFirstAdvice, StringComparison.Ordinal);
    private static string[] WorkflowArms(int repeat) => repeat == 1 ? ["current", "compile-first"] : ["compile-first", "current"];
    private static void ValidateWorkflowPlan(string split)
    {
        if (split != "development") throw new InvalidDataException("Workflow ablation permits only the two frozen development tasks; evaluation and final holdout remain sealed");
    }
    private static string ExperimentWorkflowHint(string? policy, int call, bool edited, bool passed, int verifications, string hash, bool terminal)
    {
        if (policy is null) return RepairWorkflowHint(call, edited, passed, verifications, hash, terminal);
        if (!terminal || policy != CompileFirstWorkflowPolicy) throw new InvalidDataException("Unknown workflow override");
        return string.Format(CultureInfo.InvariantCulture, policy, call, Math.Max(0, 12-call), hash, edited, passed, verifications);
    }

    internal static async Task<int> CheckWorkflowAblationAsync(CancellationToken ct)
    {
        var root = Path.Combine(Path.GetTempPath(), "dougong-workflow-ablation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var checks = new List<Check>();
        checks.Add(new("single-advice-replacement", TerminalWorkflowPolicy.Split(CurrentVerificationAdvice).Length == 2
            && CompileFirstWorkflowPolicy != TerminalWorkflowPolicy && CompileFirstWorkflowPolicy.Replace(CompileFirstAdvice, CurrentVerificationAdvice, StringComparison.Ordinal) == TerminalWorkflowPolicy, "Only one static advice paragraph differs"));
        foreach (var split in new[] { "validation", "final-holdout", "unknown" })
        {
            bool rejected=false;try { ValidateWorkflowPlan(split); } catch(InvalidDataException) { rejected=true; }
            checks.Add(new("deny-"+split,rejected,"No provider call for reserved splits"));
        }
        checks.Add(new("fixed-order", WorkflowArms(1).SequenceEqual(new[]{"current","compile-first"}) && WorkflowArms(2).SequenceEqual(new[]{"compile-first","current"}), "AB/BA order"));
        foreach (var arm in WorkflowArms(1))
        {
            var path=Path.Combine(root,arm);Directory.CreateDirectory(path);
            var capture=new WorkflowCaptureClient();var original=new List<ChatMessage>{new(ChatRole.User,"unchanged")};
            var policy=arm=="current"?null:CompileFirstWorkflowPolicy;
            using var client=new RecordingClient(capture,path,n=>ExperimentWorkflowHint(policy,n,true,false,1,"source-hash",true));
            await client.GetResponseAsync(original,cancellationToken:ct);
            await foreach(var _ in client.GetStreamingResponseAsync(original,cancellationToken:ct)) { }
            var recorded=Enumerable.Range(1,2).Select(n=>JsonDocument.Parse(File.ReadAllText(Path.Combine(path,$"request-{n:D2}.json")))).ToArray();
            try
            {
                var reminders=recorded.Select(d=>d.RootElement.GetProperty("Messages")[1].GetProperty("Text").GetString()).ToArray();
                checks.Add(new(arm+"-recorded-equals-sent",reminders.SequenceEqual(capture.Reminders) && original.Count==1 && capture.MessageCounts.All(n=>n==2),"No reminder history accumulation; exact streaming/nonstreaming recording"));
                checks.Add(new(arm+"-dynamic-state",reminders.All(t=>t!.Contains("source-hash")&&t.Contains("Verification calls used: 1/2")) && reminders[0]!.Contains("Request 1/12")&&reminders[1]!.Contains("Request 2/12"),"Same state/counter formatting"));
                checks.Add(new(arm+"-advice",reminders.All(t=>t!.Contains(arm=="current"?CurrentVerificationAdvice:CompileFirstAdvice)),"Expected condition only"));
            }
            finally {foreach(var d in recorded)d.Dispose();}
        }
        checks.Add(new("default-identical",ExperimentWorkflowHint(null,12,true,false,2,"hash",true)==RepairWorkflowHint(12,true,false,2,"hash",true),"Legacy path byte-identical"));
        bool invalid=false;try { ExperimentWorkflowHint("arbitrary",1,false,false,0,"hash",true); } catch(InvalidDataException) {invalid=true;}
        checks.Add(new("unknown-override-rejected",invalid,"No arbitrary override"));
        checks.Add(new("submission-slots-unchanged",ExperimentWorkflowHint(CompileFirstWorkflowPolicy,12,true,false,2,"hash",true).Contains("0 further requests remain") && CompileFirstWorkflowPolicy.Contains("call ONLY submit_source"),"Terminal handoff still reserved"));
        Directory.Delete(root,true);
        Console.WriteLine($"WORKFLOW ABLATION CHECK: {checks.Count(c=>c.Passed)}/{checks.Count}; no provider calls");
        return checks.All(c=>c.Passed)?0:2;
    }

    internal static async Task<int> RunWorkflowAblationAsync(string split,CancellationToken ct, bool structural = false, bool feedback = false, bool diagnostic = false, bool finalOnly = false)
    {
        ValidateWorkflowPlan(split);
        if(finalOnly && (feedback || structural || diagnostic || await CheckFinalRequestAsync(ct)!=0))return 2;
        if(diagnostic && (feedback || structural || await CheckDiagnosticContextAsync(ct)!=0))return 2;
        if(feedback && (structural || await CheckGateFeedbackAsync(ct)!=0))return 2;
        var repo=new DirectoryInfo(AppContext.BaseDirectory);
        while(repo is not null&&!File.Exists(Path.Combine(repo.FullName,"Dougong.slnx")))repo=repo.Parent;
        if(repo is null)throw new IOException("Repository missing");
        var root=repo.FullName;var corpus=Path.Combine(root,"spike","Dougong.Evolution.Experiment",finalOnly||diagnostic?"corpus-gates-v3":feedback?"corpus-gates-feedback":"corpus-next");
        var catalogBytes=await File.ReadAllBytesAsync(Path.Combine(corpus,"catalog.json"),ct);
        using var catalog=JsonDocument.Parse(catalogBytes);if(finalOnly||diagnostic)ValidateGateV3Catalog(catalog.RootElement,ByteHash(catalogBytes));else if(feedback)ValidateGateFeedbackCatalog(catalog.RootElement,ByteHash(catalogBytes));else ValidateExpandedCatalog(catalog.RootElement,ByteHash(catalogBytes));
        var selected=catalog.RootElement.GetProperty("Tasks").EnumerateArray().Where(t=>t.GetProperty("Split").GetString()=="development"&&t.GetProperty("Id").GetString() is "workspace-gates" or "resource-base").Select(t=>t.Clone()).ToArray();
        if(selected.Length!=(finalOnly||diagnostic||feedback?1:2))throw new InvalidDataException("Expected exactly the two frozen file-coordination tasks");
        var error=ChatClientFactory.TryResolve(null,out var providers,out _);
        if(error is not null||providers is null||providers.Selected.Model!="mimo-v2.6-flash"||providers.Selected.Protocol!=ChatProtocol.AnthropicMessages||providers.Selected.ReasoningEffort is not null)
            throw new ArgumentException("Use Flash / Anthropic / no reasoning_effort");
        var dir=Path.Combine(root,"artifacts","evolution",DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+(finalOnly?"-final-request-":diagnostic?"-diagnostic-context-":feedback?"-gate-feedback-":structural?"-structural-tools-":"-workflow-ablation-")+Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);Console.WriteLine((structural?"STRUCTURAL TOOLS: ":"WORKFLOW ABLATION: ")+dir);
        await File.WriteAllBytesAsync(Path.Combine(dir,"catalog.json"),catalogBytes,ct);
        await File.WriteAllTextAsync(Path.Combine(dir,"baseline.SKILL.md"),Skill,ct);
        await File.WriteAllTextAsync(Path.Combine(dir,"current-policy.txt"),TerminalWorkflowPolicy,ct);
        await File.WriteAllTextAsync(Path.Combine(dir,structural?"precommit-policy.txt":"compile-first-policy.txt"),structural?PrecommitCompilationPolicy:CompileFirstWorkflowPolicy,ct);
        await SaveAsync(dir,"manifest.json",new{
            Schema=finalOnly?"final-request-manifest.v1":diagnostic?"diagnostic-context-manifest.v1":feedback?"gate-feedback-manifest.v1":structural?"structural-tools-manifest.v1":"workflow-ablation-manifest.v1",CorpusSet=finalOnly||diagnostic?"gates-development.v3":feedback?"gates-feedback.v1":"expanded.v1",Adapter=CorpusAdapterVersion,Split=split,Repeats=2,ExpectedTrials=finalOnly||diagnostic||feedback?4:8,Tasks=selected,
            CatalogSha256=ByteHash(catalogBytes),SkillHash=Program.Hash(Skill),SystemHash=Program.Hash(RepairSystem(true)),CurrentWorkflowHash=Program.Hash(TerminalWorkflowPolicy),CompileFirstWorkflowHash=structural?null:Program.Hash(CompileFirstWorkflowPolicy),PrecommitCompilationPolicyHash=structural?Program.Hash(PrecommitCompilationPolicy):null,
            SubmissionPolicy=SubmissionPolicyVersion,SyntaxPolicy=SyntaxPolicyVersion,EditPolicy="atomic-edits.v1",WireArgumentPolicy="strict-unique-properties.v1",
            RunnerHash=ByteHash(await File.ReadAllBytesAsync(typeof(Program).Assembly.Location,ct)),AgentHash=ByteHash(await File.ReadAllBytesAsync(typeof(LoopAgentRuntime).Assembly.Location,ct)),AiHash=ByteHash(await File.ReadAllBytesAsync(typeof(ChatClientFactory).Assembly.Location,ct)),
            SyntaxParserHash=ByteHash(await File.ReadAllBytesAsync(typeof(Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree).Assembly.Location,ct)),SyntaxCoreHash=ByteHash(await File.ReadAllBytesAsync(typeof(Microsoft.CodeAnalysis.SyntaxTree).Assembly.Location,ct)),
            Seconds=180,Rounds=12,ModelCalls=12,Builds=2,PublicVerifications=2,StartedAt=DateTimeOffset.UtcNow,
            Plan=finalOnly?"One consumed development lock task, four fixed attempts current/submit-only then submit-only/current. Only request 12 tool availability and execution gate differ: submit_source only, no automatic submit or pass. Original Skill/current reminder/tools through request 11, v3 aggregate verification/grading and all budgets fixed. No retries, new candidate, reserved evaluation or activation. Adopt for further evaluation only if all four score, at least one paired whole-task pass improves and none regress. Submission count is descriptive, not a simultaneous increase requirement. Formal plan revision b excludes stopped pilot 20261209-030505-final-request-5b13b61f whose adoption rule was contradictory. Distinguish protocol completion from task success. Existing hash-bound verification validity unchanged.":diagnostic?"One consumed development lock task, four fixed attempts current/context then context/current. Same original Skill, current tools/schemas/reminder, v3 aggregate verification and grading, budgets. Only build/verify compilation-error responses add bounded hash-checked syntactic code context. No retries, candidates, reserved evaluation or activation. Adopt only if all four scored, at least one paired whole-task improvement and no regression. Report post-diagnostic next-hash compile outcomes and public behavior feedback separately.":feedback?"One consumed development task, two repeats, aggregate/isolated then isolated/aggregate. Only public execution granularity changes: aggregate 20s versus per-case 3s children under shared 20s split limit. Same 12 case bodies, original Skill/current tools/current reminder/budgets. Common isolated final grading. No retries, candidate, reserved evaluation or activation. Adopt only if all four scored, concrete public case feedback increases, at least one paired whole-task pass improves and none regress. Otherwise retain aggregate as default; diagnostic capability alone is not repair benefit.":structural?"Two related development tasks, two repeats each, current/precommit-build AB/BA order; original Skill and current reminder fixed. Only budgeted precommit compilation and corresponding tool declarations differ. Candidate checks share the two independent-build slots; at most two verifications and four compile executions total. Failed checks reject edits; exhausted independent slots explicitly fall back to syntax-only. No adaptive retries/edits, new candidates, reserved evaluation or activation. Primary outcome: at least one non-build public check reaches the model. No adoption unless no unscored trials, behavior-feedback trials increase and at least one scored pair improves with no regressions.":"Two related development tasks, two repeats each, AB/BA order; original Skill and tools/budgets fixed. Only one reminder advice paragraph differs. No adaptive retries or edits, candidates, reserved evaluation or activation. Primary outcome: at least one non-build public check reaches the model; report scored repair outcomes separately, unsubmitted attempts unscored. No adoption unless no unscored trials, workflow increases behavior-feedback trials and improves at least one scored pair with no regressions."
        },ct);
        if(finalOnly) await FreezeFinalRequestAsync(root,corpus,dir,ct);
        if(diagnostic) await FreezeDiagnosticContextAsync(root,corpus,dir,ct);
        if(feedback) await FreezeGateFeedbackAsync(root,corpus,dir,ct);
        var tools=new List<Check>(await CheckToolsAsync(Path.Combine(dir,"tool-checks"),ct));
        tools.AddRange(await CheckCorpusBoundaryAsync(Path.Combine(dir,"boundary-checks"),ct));tools.AddRange(await CheckAtomicEditsAsync(Path.Combine(dir,"atomic-checks"),ct));tools.AddRange(await CheckSyntaxEditsAsync(Path.Combine(dir,"syntax-checks"),ct));tools.AddRange(await CheckSubmissionAsync(Path.Combine(dir,"submission-checks"),ct));
        await SaveAsync(dir,"tool-checks.json",tools,ct);bool valid=tools.All(c=>c.Passed);
        var tasks=new List<CorpusTask>();var controls=new List<object>();
        foreach(var definition in selected)
        {
            var task=await LoadCorpusTaskAsync(root,corpus,definition,ct);tasks.Add(task);
            foreach(var (label,source) in new[]{("before",task.BeforeSource),("fixed",task.FixedSource)})
            {
                var work=Path.Combine(dir,"controls",task.Id,label);await PrepareCorpusAsync(work,task,source,ct);
                foreach(var cases in new[]{"public","acceptance"})
                {
                    var checks=await VerifyCorpusAsync(work,task,cases,ct);
                    var expected=label=="before"?definition.GetProperty("ExpectedBeforeFailures").GetProperty(cases).EnumerateArray().Select(c=>c.GetString()!).ToArray():[];
                    bool passed=checks.Where(c=>!c.Passed).Select(c=>c.Name).SequenceEqual(expected);valid&=passed;
                    controls.Add(new{Task=task.Id,Revision=label,Cases=cases,Passed=passed,Checks=checks});
                    Console.WriteLine($"WORKFLOW CONTROL {task.Id} {label} {cases}: {checks.Count(c=>c.Passed)}/{checks.Length}");
                }
            }
        }
        await SaveAsync(dir,"controls.json",new{Passed=valid,Controls=controls},ct);if(!valid)return 2;
        var trials=new List<CorpusTrial>();
        Task Report(bool complete)=>SaveAsync(dir,"report.json",new{Schema=finalOnly?"final-request-report.v1":diagnostic?"diagnostic-context-report.v1":feedback?"gate-feedback-report.v1":structural?"structural-tools-report.v1":"workflow-ablation-report.v1",Split=split,Repeats=2,ExpectedTrials=finalOnly||diagnostic||feedback?4:8,Complete=complete,Trials=trials,Conclusion="Development workflow experiment only; no Skill optimization, reserved evaluation or activation."},CancellationToken.None);
        await Report(false);
        foreach(var task in tasks)for(int repeat=1;repeat<=2;repeat++)foreach(var arm in finalOnly ? (repeat==1?new[]{"current","submit-only"}:new[]{"submit-only","current"}) : diagnostic ? (repeat==1?new[]{"current","context"}:new[]{"context","current"}) : feedback ? (repeat==1?new[]{"aggregate","isolated"}:new[]{"isolated","aggregate"}) : structural ? StructuralArms(repeat) : WorkflowArms(repeat))
        {
            var trialDir=Path.Combine(dir,task.Id,"repeat-"+repeat,arm);Directory.CreateDirectory(trialDir);
            var work=Path.Combine(trialDir,"repair","workspace");var policy=finalOnly||diagnostic||feedback||structural||arm=="current"?null:CompileFirstWorkflowPolicy;var precommit=structural&&arm=="precommit-build";
            await SaveAsync(trialDir,"task-manifest.json",new{Arm=arm,Repeat=repeat,Task=task.Definition,ContractHash=Program.Hash(task.Contract),SkillHash=Program.Hash(Skill),WorkflowPolicyHash=Program.Hash(policy??TerminalWorkflowPolicy),CompilationPolicy=precommit?PrecommitCompilationPolicyVersion:"syntax-only.v1"},ct);
            try{
                await PrepareCorpusAsync(work,task,task.BeforeSource,ct);
                var compileDirectory=Path.Combine(trialDir,"candidate-compile");
                if(structural) await PrepareCorpusAsync(compileDirectory,task,task.BeforeSource,ct);
                var compileAttempts=0;
                async Task<ProcessResult> CompileCandidate(string candidate,CancellationToken token)
                {
                    var number=++compileAttempts;var hash=Program.Hash(candidate);
                    await File.WriteAllTextAsync(Path.Combine(compileDirectory,task.Target),candidate,token);
                    await File.WriteAllTextAsync(Path.Combine(compileDirectory,$"candidate-{number:D2}.cs.txt"),candidate,token);
                    var result=await Execution.ProcessAsync(compileDirectory,["build","Fixture.csproj","--no-restore","--nologo","-v","quiet"],60,token);
                    var redacted=result.Output.Replace(compileDirectory+Path.DirectorySeparatorChar,"",StringComparison.Ordinal);
                    await File.WriteAllTextAsync(Path.Combine(compileDirectory,$"build-{number:D2}.txt"),redacted,token);
                    await SaveAsync(compileDirectory,$"build-{number:D2}.json",new{Number=number,CandidateHash=hash,result.ExitCode,OutputHash=Program.Hash(redacted),CasesExecuted=false},token);
                    return new ProcessResult(result.ExitCode,redacted);
                }
                var state=new RepairState(work){FinalRequestOnly=finalOnly&&arm=="submit-only",DiagnosticContext=diagnostic&&arm=="context",TerminalSubmission=true,SubmissionDirectory=Path.Combine(trialDir,"handoff"),AtomicEdits=true,SyntaxGuard=true,TargetFile=task.Target,ProjectFile="Fixture.csproj",SupportFiles=task.Support.Keys.ToArray(),CandidateCompileDirectory=precommit?compileDirectory:null,CompileCandidate=precommit?CompileCandidate:null,VerifyPublic=token=>VerifyCorpusAsync(work,task,"public",token,feedback&&arm=="isolated")};
                await RunRepairSessionAsync(trialDir,task.BeforeSource,task.Contract,state,async(submitted,token)=>{var sealedWork=Path.Combine(trialDir,"sealed-submission");await PrepareCorpusAsync(sealedWork,task,submitted,token);return[..await VerifyCorpusAsync(sealedWork,task,"public",token,feedback),..await VerifyCorpusAsync(sealedWork,task,"acceptance",token,feedback)];},ct,task.Id,workflowPolicy:policy);
                using var result=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(trialDir,"report.json"),ct));using var submission=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(trialDir,"submission.json"),ct));var r=result.RootElement;var checks=r.GetProperty("Checks").EnumerateArray().ToArray();
                trials.Add(new(task.Id,repeat,r.GetProperty("Status").GetString()!,submission.RootElement.GetProperty("Outcome").GetString(),checks.Count(c=>c.GetProperty("Passed").GetBoolean()),checks.Length,r.GetProperty("PublicPassForFinalSource").GetBoolean(),trialDir,arm));
            }catch(Exception ex)when(ex is not OperationCanceledException){await SaveAsync(trialDir,"adapter-error.json",new{Failure=ex.GetType().Name},CancellationToken.None);trials.Add(new(task.Id,repeat,"adapter-infrastructure-failed",null,0,0,false,trialDir,arm));}
            await Report(false);Console.WriteLine($"WORKFLOW TRIAL {task.Id} #{repeat} {arm}: {trials[^1].Status}; {trials[^1].Passed}/{trials[^1].Total}");
        }
        await Report(true);return trials.Any(t=>t.Status.Contains("infrastructure",StringComparison.Ordinal))?2:trials.All(t=>t.Status=="passed")?0:1;
    }
}
