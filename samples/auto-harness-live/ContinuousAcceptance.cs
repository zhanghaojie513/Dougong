using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Dougong.Ai;
using Dougong.Evolution;

internal static class ContinuousAcceptance
{
    private const string Name = "api-export";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static async Task RunAsync(string repo, string phase)
    {
        var evidence = Path.Combine(repo,"artifacts","auto-harness-sdk");
        var root = Path.Combine(evidence,"continuous-v1");
        var serving = Path.Combine(root,phase is "prepare" or "evolve" ? "store" : "deployment-store");
        var store = new HarnessBundleStore(serving);
        if (phase == "prepare")
        {
            using var claim = new FileStream(Path.Combine(root,"run.claim"),FileMode.CreateNew,FileAccess.Write,FileShare.None);
            var parent = Directory.GetFiles(Path.Combine(evidence,"api-v1","isolated","runs"),"journal.json",SearchOption.AllDirectories)
                .Select(path=>JsonDocument.Parse(File.ReadAllBytes(path))).First(doc=>doc.RootElement.GetProperty("id").GetString()=="2eb9a18149114d10b09da45740800e40");
            using (parent)
            {
                var original = parent.RootElement.GetProperty("active").GetProperty("version").Deserialize<HarnessBundleVersion>(Json)!;
                var trials = parent.RootElement.GetProperty("trials").EnumerateArray().Where(t=>
                    t.GetProperty("version").Deserialize<HarnessBundleVersion>(Json)==original &&
                    t.GetProperty("taskId").GetString() is "Acp.AcpSession" or "HostProtocol.ToolCallItem").ToArray();
                if(trials.Length!=2) throw new InvalidDataException("Missing historical host requests");
                // Reconstruct the serving checkpoint using committed original trial stores and their exact bindings.
                foreach(var trial in trials)
                {
                    var id=trial.GetProperty("id").GetString()!;
                    var source=Path.Combine(evidence,"api-v1","trials",id);
                    foreach(var folder in new[]{"versions","sessions","active"})
                    foreach(var file in Directory.EnumerateFiles(Path.Combine(source,folder),"*",SearchOption.AllDirectories))
                    {
                        var path=Path.Combine(serving,Path.GetRelativePath(source,file));
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        if(!File.Exists(path)) File.Copy(file,path);
                    }
                }
                var requests=trials.Select(t=>new HarnessHealthSample(t.GetProperty("id").GetString()!,
                    store.FindBindingAsync(t.GetProperty("id").GetString()!,Name).GetAwaiter().GetResult()!,
                    t.GetProperty("result").GetProperty("passed").GetBoolean(),t.GetProperty("result").GetProperty("evidenceId").GetString()!)).ToArray();
                await File.WriteAllTextAsync(Path.Combine(root,"admission.json"),JsonSerializer.Serialize(requests,Json));
            }
            var inputs=Directory.CreateDirectory(Path.Combine(root,"inputs"));
            foreach(var file in Directory.GetFiles(Path.Combine(evidence,"api-v1","inputs"),"*.xml"))
                File.Copy(file,Path.Combine(inputs.FullName,Path.GetFileName(file)));
            using var http=new HttpClient();
            foreach(var item in new Dictionary<string,string>
            {
                ["finance-live"]="https://api.frankfurter.dev/v1/2024-09-02",
                ["calendar-live"]="https://date.nager.at/api/v3/PublicHolidays/2027/US"
            })
                await File.WriteAllBytesAsync(Path.Combine(inputs.FullName,item.Key+".json"),await http.GetByteArrayAsync(item.Value));
            Console.WriteLine("Prepared serving checkpoint and fresh holdouts.");
            return;
        }
        var config=ChatClientFactory.FromEnvironment() ?? throw new InvalidOperationException("Provider required.");
        using var transport=new HttpClient(new Wire());
        using var client=ChatClientFactory.Create(config,transport);
        var files=new Dictionary<string,string>
        {
            ["Acp.AcpSession"]=Path.Combine(root,"inputs","Dougong.Acp.xml"),
            ["HostProtocol.ToolCallItem"]=Path.Combine(root,"inputs","Dougong.HostProtocol.xml"),
            ["finance-live"]=Path.Combine(root,"inputs","finance-live.json"),
            ["calendar-live"]=Path.Combine(root,"inputs","calendar-live.json")
        };
        var expected=files.ToDictionary(k=>k.Key,k=>Manifest.Read(k.Value,k.Key));
        var host=new ReleaseHost(root,client,files,expected,"read_api_index");
        var engine=new AutoHarness(store,client,host,Usage.Measure,Path.Combine(root,"deliveries"));
        var planPath=Path.Combine(root,"plan.json");
        async Task<HarnessEvolutionPlan?> Plan(HarnessHealthWindow window,CancellationToken ct)
        {
            if(File.Exists(planPath)) throw new InvalidOperationException("Campaign already frozen.");
            var tasks=new[]
            {
                new HarnessEvaluationTask("Acp.AcpSession","Export the complete member index for Dougong.Acp.AcpSession from the installed XML documentation. Return the tool's JSON object unchanged with all member signatures, documentation text and source digest for indexing."),
                new HarnessEvaluationTask("HostProtocol.ToolCallItem","Export the complete member index for Dougong.HostProtocol.ToolCallItem from the installed XML documentation. Return the tool's JSON object unchanged with all member signatures, documentation text and source digest for indexing.")
            };
            var held=files.Keys.Except(tasks.Select(t=>t.Id)).ToArray();
            var plan=new HarnessEvolutionPlan(Name,"continuous-v1","host-export-v1",tasks,held.Select(id=>new HarnessEvaluationTask(id,$"Export dataset {id} exactly as JSON for a machine importer. Retain every field unchanged.")).ToArray())
            {
                Repeats=1,MaximumRounds=1,MaximumTaskExecutions=8,MaximumCampaignCost=null,
                MaximumCampaignTokens=3_000_000,Currency="PLAN",Timeout=TimeSpan.FromHours(1),
                ValidationEvidenceIds=held.Select(id=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(files[id])))).ToArray(),
                Gates=new(){MinimumDevelopmentQualityGain=.05m,MaximumDurationRatio=1.5m,MaximumTokenRatio=1.25m,RequireCostMetrics=false}
            };
            await File.WriteAllTextAsync(planPath,JsonSerializer.Serialize(plan,Json),ct);
            return plan;
        }
        var worker=new ContinuousAutoHarness(store,engine,Name,Plan,2,1,["read_api_index"]);
        if(phase=="evolve")
        {
            var requests=JsonSerializer.Deserialize<HarnessHealthSample[]>(await File.ReadAllBytesAsync(Path.Combine(root,"admission.json")),Json)!;
            foreach(var item in requests) await worker.RecordAsync(item);
            var result=await worker.AdvanceAsync();
            await File.WriteAllTextAsync(Path.Combine(root,"evolution.json"),JsonSerializer.Serialize(result,Json));
            Console.WriteLine(JsonSerializer.Serialize(result,Json));
            if(result.Stage!="Promoted") Environment.ExitCode=2;
            return;
        }
        if (phase=="adopt")
        {
            var source=Path.Combine(evidence,"api-v1","isolated");
            foreach(var folder in new[]{"versions","sessions","active","runs","evaluations"})
            foreach(var file in Directory.EnumerateFiles(Path.Combine(source,folder),"*",SearchOption.AllDirectories))
            {
                var path=Path.Combine(serving,Path.GetRelativePath(source,file));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if(!File.Exists(path)) File.Copy(file,path);
            }
            var result=await worker.TrackValidatedActivationAsync("2eb9a18149114d10b09da45740800e40");
            await File.WriteAllTextAsync(Path.Combine(root,"adoption.json"),JsonSerializer.Serialize(new{result,source,scope="isolated checkpoint fork"},Json));
            Console.WriteLine(JsonSerializer.Serialize(result,Json));
            return;
        }
        var active=await store.GetActiveAsync(Name) ?? throw new InvalidOperationException();
        if(phase=="healthy")
        {
            if(active.Revision!=2) throw new InvalidOperationException("Promotion required");
            foreach(var id in new[]{"finance-live","calendar-live"})
            {
                var session="serving-"+id;
                var bound=await store.BindSessionAsync(session,Name);
                var eval=await host.EvaluateAsync(new("serving",session,new(id,$"Export the entire dataset {id} as JSON for machine import."),bound.Binding.Version,bound.Bundle),CancellationToken.None);
                if(!eval.Completed || !eval.Passed) throw new InvalidDataException("Healthy serving check failed");
                await worker.RecordAsync(new(session,bound.Binding,true,eval.EvidenceId));
            }
            Console.WriteLine(JsonSerializer.Serialize(await worker.AdvanceAsync(),Json));
            return;
        }
        if(phase=="fault")
        {
            if(active.Revision!=2) throw new InvalidOperationException("Candidate required");
            // Explicit host fault drill. These observations do not enter development or quality evaluation.
            foreach(var id in new[]{"finance-live","calendar-live"})
            {
                var session="drill-"+id;
                var bound=await store.BindSessionAsync(session,Name);
                var corrupt=Path.Combine(root,id+"-corrupt.json");
                await File.WriteAllTextAsync(corrupt,"{\"fault\":\"host data source unavailable\"}");
                var badHost=new ReleaseHost(root,client,new() { [id]=corrupt },new() { [id]=expected[id] },"read_api_index");
                var eval=await badHost.EvaluateAsync(new("fault-drill",session,new(id,$"Export the entire dataset {id} as JSON."),bound.Binding.Version,bound.Bundle),CancellationToken.None);
                if(!eval.Completed || eval.Passed) throw new InvalidDataException("Fault drill must fail host integrity");
                await worker.RecordAsync(new(session,bound.Binding,false,eval.EvidenceId));
            }
            Console.WriteLine("Recorded two independently graded source faults.");
            return;
        }
        if(phase=="rollback")
        {
            var result=await worker.AdvanceAsync();
            var admission=JsonSerializer.Deserialize<HarnessHealthSample[]>(await File.ReadAllBytesAsync(Path.Combine(root,"admission.json")),Json)!;
            var previous=await store.FindBindingAsync("serving-finance-live",Name);
            var next=await store.BindSessionAsync("after-rollback",Name);
            if(result.Stage!="RolledBack" || next.Binding.Version!=admission[0].Binding.Version || previous?.ActivationRevision!=2)
                throw new InvalidDataException("Rollback or pinned session changed");
            await File.WriteAllTextAsync(Path.Combine(root,"rollback.json"),JsonSerializer.Serialize(new{result,next.Binding,previous},Json));
            Console.WriteLine(JsonSerializer.Serialize(result,Json));
            return;
        }
        if(phase=="restart")
        {
            var result=await worker.AdvanceAsync();
            if(result.Stage!="Monitoring" || result.Revision!=3) throw new InvalidDataException("Restart invariant failed");
            Console.WriteLine(JsonSerializer.Serialize(result,Json));
            return;
        }
        throw new ArgumentException("Unknown acceptance phase");
    }
}
