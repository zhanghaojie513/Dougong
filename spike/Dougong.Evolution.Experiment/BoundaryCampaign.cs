using System.Text.Json;
using Dougong.Ai;
using Dougong.Evolution;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private const string BoundaryProfile = "tools-public-boundaries-v1";
    internal static async Task<int> RunBoundaryAsync(bool model, CancellationToken ct, int batch = 1)
    {
        var (profile,folder,expected,first,second) = batch switch
        {
            1 => (BoundaryProfile,"corpus-boundary","04AA05FF72FE8F2AB3BCC67B74D26E9F54FFB18C483FB9BC5AF04B7A6BC927F0","wordmark-space","clip-head"),
            3 => (GuardProfile,"corpus-guard","08D42AFEC73280636282B3BE357C9FE71EFE1CBE18737BA28A84BA23BAA1F2DA","schema-union","panel-unknown"),
            4 => (ActionsProfile,"corpus-actions","5EDA0319F68DA074EC01C25510817060F77F1D1F72E70AD8EE4BB1ED9CB4F58B","retain-window","provider-append"),
            5 => (DirectedProfile,"corpus-directed","1B6CE4B3F97316BA69103E80713268EB22906332A574089208DA27DBF5845971","message-cost","unknown-effects"),
            6 => (TransactionProfile,"corpus-transaction","913768D78DF84A7462AA9FDA27816CE53EB2F46CB75411576B3942C484F40028","wire-fields","theme-freeze"),
            8 => (ReadFirstProfile,"corpus-read-first","38FD31F4A7381422D44800153852CAD3052A9E0E64603E363FFC3B6C81CAC5B9","cursor-view","display-info"),
            7 => (SurfaceProfile,"corpus-surface","F55328E0166BAB66D682C2C7924D61D9E70B75FC4CADD3BFCED90803DD3DE833","handle-lifecycle","diagnostic-stage"),
            _ => throw new ArgumentOutOfRangeException(nameof(batch))
        };
        var guard = batch >= 3;
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "Dougong.slnx"))) repo = repo.Parent;
        if (repo is null) throw new IOException();
        var root = Path.Combine(repo.FullName, "artifacts", "auto-harness-boundary");
        var dir = Path.Combine(root, model ? $"batch-{batch}" : "check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Console.WriteLine(dir);
        var corpus = Path.Combine(repo.FullName,"spike","Dougong.Evolution.Experiment",folder);
        var bytes = await File.ReadAllBytesAsync(Path.Combine(corpus,"catalog.json"), ct);
        using var doc = JsonDocument.Parse(bytes);
        var tasks = new Dictionary<string, CorpusTask>();
        foreach (var definition in doc.RootElement.GetProperty("Tasks").EnumerateArray())
        {
            var task = await LoadCorpusTaskAsync(repo.FullName, corpus, definition, ct, definition.GetProperty("Split").GetString()!);
            tasks.Add(task.Id,task);
        }
        if (ByteHash(bytes)!=expected) throw new InvalidDataException("Catalog drift");
        if (guard && !tasks.Keys.SequenceEqual(new[]{first,second,"preview-limit","scalar-status","plan-readonly","stream-sentinels"}))
            throw new InvalidDataException("Guarded task partitions differ from plan");
        if (!model) { if (batch == 8) await CheckReadFirstAsync(root,dir,ct); if (batch >= 7) await CheckSurfaceReplayAsync(repo.FullName,ct); if (guard) await ReplayGuardAsync(repo.FullName,dir,ct); await CheckDiverseLiveControlsAsync(dir, tasks, ct); return 0; }
        var error = ChatClientFactory.TryResolve(null, out var providers, out _);
        if (error is not null || providers is null || providers.Selected.Model != "mimo-v2.6-flash" ||
            providers.Selected.Protocol != ChatProtocol.AnthropicMessages || providers.Selected.ReasoningEffort is not null)
            throw new InvalidDataException("Provider missing or configuration changed");
        var reserved = Path.Combine(repo.FullName, "artifacts", "evolution-sdk", "history", "reserved-expanded-validation.claim.json");
        if (File.Exists(reserved)) throw new InvalidDataException("Original reserved dataset already consumed");
        var prior = Path.Combine(repo.FullName, "artifacts", "auto-harness-live", "submission-batch-1");
        using var previous = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(prior,"plan.json"),ct));
        var originalExtension = previous.RootElement.GetProperty("OriginalExtension").Deserialize<HarnessExtensionReference>(Program.Json)!;
        var packages = Path.Combine(prior,"packages");
        await HarnessExtensionPackages.VerifyAsync(packages,originalExtension,ct);

        var initial = new HarnessBundle("repository-repair", [
            new(HarnessAssetKind.SystemPrompt, "method", "Read the task and affected source. Trace the input to the incorrect behavior. Make a minimal general repair, preserve public contracts and resource bounds, and run the public examples. Use their actual results to correct failures before finishing. Do not infer behavioral success from compilation alone."),
            new(HarnessAssetKind.ContextPolicy, "context", JsonSerializer.Serialize(new HarnessContextPolicy(128000, 8192))),
            new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy(HarnessRepairTools))),
            new(HarnessAssetKind.CompletionCheck, "completion", JsonSerializer.Serialize(new HarnessCompletionPolicy(["compiled", "task"]))),
            new(HarnessAssetKind.ExecutionExtension, "execution", JsonSerializer.Serialize(originalExtension, new JsonSerializerOptions(JsonSerializerDefaults.Web))) ]);
        var candidate = initial with { Assets = initial.Assets.Select(a => a.Kind == HarnessAssetKind.ToolPolicy
            ? a with { Target = profile, Content = profile == ReadFirstProfile ? JsonSerializer.Serialize(new HarnessToolPolicy(["read_file","apply_edits","submit_source"])) : profile is SurfaceProfile or TransactionProfile ? JsonSerializer.Serialize(new HarnessToolPolicy(["apply_edits","submit_source"])) : a.Content } : a).ToArray() };
        await using var claim = new FileStream(Path.Combine(dir,"run.claim"),FileMode.CreateNew,FileAccess.Write,FileShare.None);
        var store = new HarnessBundleStore(Path.Combine(dir,"bundles"));
        var version = await store.ImportAsync(initial,ct);
        if (version != previous.RootElement.GetProperty("Policy").GetProperty("Original").Deserialize<HarnessBundleVersion>(Program.Json))
            throw new InvalidDataException("Baseline drift");
        var next = await store.ImportAsync(candidate,ct);
        await store.ActivateAsync(version,0,"Isolated semantic boundary evaluation",ct);
        HarnessEvaluationTask TaskFor(string id) => new(id,tasks[id].Contract);
        var plan = new HarnessEvolutionPlan(initial.Name,$"boundary-transfer-{batch}",profile,
            [TaskFor(first),TaskFor(second)],[TaskFor("preview-limit"),TaskFor("scalar-status")])
        {
            ValidationEvidenceIds = ["2f91a89-preview","11737c4-scalar"],
            MaximumRounds = 1, Repeats = 1, MaximumTaskExecutions = 8, MaximumCampaignTokens = 3_000_000,
            MaximumCampaignCost = null, Currency = "PLAN", Timeout = TimeSpan.FromMinutes(60),
            Promotion = HarnessPromotionMode.CandidateOnly,
            Gates = new() { MinimumDevelopmentQualityGain = .05m, MaximumDurationRatio = 1.5m, MaximumTokenRatio = 1.25m, RequireCostMetrics = false }
        };
        var runner = typeof(Program).Assembly.Location;
        await SaveAsync(dir,"plan.json",new { plan, original = version, candidate = next,
            Catalog = ByteHash(bytes), Runner = ByteHash(await File.ReadAllBytesAsync(runner,ct)),
            Model = providers.Selected.Model, Seconds=420, Requests=12, Main=8192, Submit=256, Builds=2, Public=2,
            Reserved = new[]{"plan-readonly","stream-sentinels"}, PerfectBaseline = "Complete diagnostic pairs only, no validation or promotion" },ct);
        File.Copy(runner,Path.Combine(dir,"runner.dll"));
        await File.WriteAllBytesAsync(Path.Combine(dir,"catalog.json"),bytes,ct);
        var executor = new RealBundleEvaluator(dir,tasks,reserved,failureHandoff:true,reliableHandoff:true,executablePackages:packages);
        long tokens=0;
        async Task<HarnessTaskEvaluation> Account(IHarnessBundleEvaluator impl,HarnessEvaluationRequest request,CancellationToken token)
        {
            if(tokens>=3_000_000) throw new InvalidOperationException("Token limit");
            var evaluation=await impl.EvaluateAsync(request,token);
            var usage=evaluation.Metrics?.Usage.Tokens;
            if (guard && usage is not null)
            {
                var traces = Directory.GetFiles(Path.Combine(dir,"trials",request.TrialId,"repair"),"transport-*.json", SearchOption.AllDirectories);
                if (traces.Length is 0 or > 12) throw new InvalidDataException("Request count outside budget");
                foreach (var trace in traces)
                {
                    using var transport = JsonDocument.Parse(await File.ReadAllTextAsync(trace,token));
                    var snapshots = transport.RootElement.GetProperty("UsageSnapshots");
                    if (snapshots.GetArrayLength() < 2 || !snapshots[snapshots.GetArrayLength()-1].TryGetProperty("output_tokens",out var output)
                        || output.GetInt64() < 0) usage = null;
                }
            }
            tokens=checked(tokens+(usage??0));
            await SaveAsync(dir,"usage.json",new { Known=tokens, Unknown=usage is null },CancellationToken.None);
            if(usage is null || tokens>3_000_000) throw new InvalidOperationException("Unknown or over budget");
            return evaluation;
        }
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromHours(1));
        var token=deadline.Token;
        var engine=new HarnessEvolutionEngine(store,new BoundaryOptimizer(candidate,profile),
            new LiveHostEvaluator((request,t)=>Account(executor,request,t)));
        var result=await engine.RunAsync(plan,token);
        await SaveAsync(dir,"evaluation.json",result,CancellationToken.None);
        var outcome=result.Outcome.ToString();
        if(result.Outcome==HarnessEvolutionOutcome.NoImprovement && result.Rounds==0 && result.TaskExecutions==2)
        {
            foreach(var task in plan.DevelopmentTasks)
                await Account(executor,new(result.RunId,Guid.NewGuid().ToString("N"),task,next,candidate),token);
        }
        if(result.Outcome==HarnessEvolutionOutcome.ValidatedCandidate && result.Candidate==next)
        {
            if(await AcceptLiveReservedAsync(dir,tasks,executor,Account,initial,version,candidate,result,plan.Gates,token))
            {
                var delivery=Path.Combine(dir,"delivery");
                Directory.CreateDirectory(delivery);
                await SaveAsync(delivery,"bundle.json",candidate,token);
                await SaveAsync(delivery,"journal.json",await store.ReadRunJournalAsync(result.RunId,token),token);
                File.Copy(Path.Combine(dir,"reserved-result.json"),Path.Combine(delivery,"reserved-result.json"));
                File.Copy(Path.Combine(dir,"plan.json"),Path.Combine(delivery,"plan.json"));
                File.Copy(Path.Combine(dir,"runner.dll"),Path.Combine(delivery,"runner.dll"));
                File.Copy(typeof(HarnessCheckSnapshot).Assembly.Location,Path.Combine(delivery,"Dougong.Evolution.dll"));
                File.Copy(HarnessExtensionPackages.Resolve(packages,originalExtension),HarnessExtensionPackages.Resolve(delivery,originalExtension));
                await HarnessExtensionPackages.VerifyAsync(delivery,originalExtension,token);
                var package=Path.Combine(dir,"boundary.zip");
                global::System.IO.Compression.ZipFile.CreateFromDirectory(delivery,package);
                using var archive=global::System.IO.Compression.ZipFile.OpenRead(package);
                using var stream=archive.GetEntry("bundle.json")!.Open();
                if(await store.ImportAsync((await JsonSerializer.DeserializeAsync<HarnessBundle>(stream,Program.Json,token))!,token)!=next)
                    throw new InvalidDataException("Delivered bundle differs");
                await SaveAsync(dir,"receipt.json",new { package, Hash=ByteHash(await File.ReadAllBytesAsync(package,token)), next },token);
                await store.ActivateAsync(next,1,"Boundary verification accepted "+result.RunId,token);
                outcome="Promoted";
            }
            else outcome="ReservedRejected";
        }
        await SaveAsync(dir,"result.json",new { outcome,tokens,Active=await store.GetActiveAsync(initial.Name,ct) },ct);
        Console.WriteLine(outcome);
        return 0;
    }
    private sealed class BoundaryOptimizer(HarnessBundle candidate,string profile) : IHarnessBundleOptimizer
    {
        public Task<HarnessOptimizationProposal> ProposeAsync(HarnessOptimizationRequest request,CancellationToken ct)
            => Task.FromResult(new HarnessOptimizationProposal(candidate,profile == ReadFirstProfile ? "Require native target reads before editing and stop prose before it consumes the repair window." : profile == SurfaceProfile ? "Validate fully qualified public declarations before spending build and public slots." : profile == TransactionProfile ? "Restrict dispatch to the declared action and bind staged verification to submission." : profile == DirectedProfile ? "Bind the next action to staged editing or checked handoff and charge compile failures to the build pool." : profile == ActionsProfile ? "Require a declared tool on repair calls, provide public examples and stage edits against the retained checks." : profile == GuardProfile ? "Stage complete edits and reject lost public passes before commit." : "Run public boundary probes on the first edit before public success can trigger handoff.",
                request.Observations.Select(o=>o.TaskId).ToArray(),new(0,null,"PLAN")));
    }

    private static async Task<HistoricalCheck[]> BoundaryFeedbackAsync(string dir,string work,CorpusTask task,CancellationToken ct)
    {
        var split=task.Definition.GetProperty("Cases").TryGetProperty("probe",out _) ? "probe" : "public";
        var hash=Program.Hash(await File.ReadAllTextAsync(Path.Combine(work,task.Target),ct));
        var checks=await VerifyCorpusAsync(work,task,split,ct);
        await SaveAsync(dir,"probe-"+Guid.NewGuid().ToString("N")+".json",new { hash,split,checks },ct);
        return checks;
    }
}
