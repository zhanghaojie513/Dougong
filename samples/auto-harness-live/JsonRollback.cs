using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Dougong.Agent;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

// Never inject faults into the original deployment. Restore a private, checksummed snapshot.
internal static class JsonRollback
{
    public static async Task Run(string archive, string destination, string? manifest = null, bool multi = false, string? toolHistory=null, string? witnesses=null, string? recoveryHistory=null)
    {
        if (Directory.Exists(destination) || File.Exists(destination)) throw new IOException("Expected a new directory.");
        using (var file = File.OpenRead(archive))
            if (Convert.ToHexString(SHA256.HashData(file)) != File.ReadAllText(archive + ".sha256").Trim())
                throw new InvalidDataException("Backup hash mismatch.");
        var config = new FileInfo(archive).Directory!.Name;
        ZipFile.ExtractToDirectory(archive, destination);
        using var model = new FaultModel();
        var projects = multi ? JsonSerializer.Deserialize<HarnessProject[]>(File.ReadAllBytes(manifest!))! : null;
        var portfolio = multi ? new HarnessProjectCatalog(projects!) : null;
        if (toolHistory != null)
        {
            var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var history = JsonSerializer.Deserialize<HarnessTaskEvaluation[]>(File.ReadAllBytes(toolHistory),json)!;
            portfolio = witnesses == null ? portfolio!.WithToolHistory(history) :
                HarnessProjectCatalog.WithDataFlow(projects!,history,
                    JsonSerializer.Deserialize<HarnessProjectWitness[]>(File.ReadAllBytes(witnesses),json)!);
        }
        if (recoveryHistory != null)
            portfolio = portfolio!.WithRecoveryHistory(JsonSerializer.Deserialize<HarnessTaskEvaluation[]>(
                File.ReadAllBytes(recoveryHistory),new JsonSerializerOptions(JsonSerializerDefaults.Web))!);
        var cases = multi || manifest == null ? null : JsonSerializer.Deserialize<HarnessEditCase[]>(File.ReadAllBytes(manifest))
            ?? throw new InvalidDataException();
        var catalog = cases == null ? null : new HarnessEditCatalog(cases);
        var name = multi ? "code-project" : catalog == null ? "daily-json" : "code-edit";
        var service = portfolio != null
            ? await portfolio.OpenAsync(destination, config, model, u => new(u.TotalTokenCount, null, "PLAN"))
            : catalog != null
            ? await catalog.OpenAsync(destination, config, model, u => new(u.TotalTokenCount, null, "PLAN"))
            : await HarnessService.OpenAsync(HarnessJsonTasks.Options(destination, config), model,
            u => new(u.TotalTokenCount, null, "PLAN"), _ => [], new Deny());
        var promoted = await service.ActiveAsync() ?? throw new InvalidDataException();
        if (promoted.Revision != 2 || promoted.PreviousVersion == null) throw new InvalidDataException();
        var store = new HarnessBundleStore(Path.Combine(destination, "store"));
        var pinned = await store.BindSessionAsync("pinned", name);
        var submissions = new Dictionary<string, Dictionary<string, string>>();
        if (multi)
        {
            var log = Directory.GetFiles(Path.Combine(destination, "store", "runs"), "journal.json", SearchOption.AllDirectories).Single();
            var journal = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(log));
            var dev = journal.GetProperty("plan").GetProperty("developmentTasks").EnumerateArray()
                .Select(t => t.GetProperty("id").GetString()!).ToHashSet();
            foreach (var row in journal.GetProperty("trials").EnumerateArray())
            {
                var id = row.GetProperty("taskId").GetString()!;
                if (!dev.Contains(id) || !row.GetProperty("result").GetProperty("passed").GetBoolean()) continue;
                var file = Path.Combine(destination, "projects", row.GetProperty("id").GetString() + ".json");
                submissions[id] = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllBytes(file))!;
            }
            string Identity(HarnessProject p) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(portfolio!.Example(p.Id).Key)));
            projects = projects!.Where(p => dev.Contains(Identity(p))).OrderByDescending(p => submissions.ContainsKey(Identity(p))).ToArray();
            if (projects.Length != 10 || submissions.Count < 7) throw new InvalidDataException("Missing verified development submissions.");
        }
        for (int i = 0; i < 10; i++)
        {
            model.Step = 0;
            model.Edit = cases?[i + 2];
            model.Retry = i == 0;
            var example = multi ? portfolio!.Example(projects![i].Id) : model.Edit != null ? catalog!.Example(model.Edit.File) : HarnessJsonTasks.Recognize($"请将以下各行按原顺序转成字符串数组，只返回 JSON 数组。\nleft-{i}\nright-{i}")!;
            model.Fault = i >= 7;
            if (multi)
                model.Modules = model.Fault ? projects![i].Files : submissions[Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(example.Key)))];
            var reply = await service.ServeAsync("drill-" + i, example);
            if (!reply.Recorded || reply.Evaluation.Passed != !model.Fault || reply.Binding.Version != promoted.Version)
                throw new InvalidOperationException("Unexpected drill evidence.");
            if ((multi || model.Edit != null) && reply.Evaluation.ExecutionEvidence!.Value.GetProperty("rejectedEdits").GetInt32()
                != (model.Fault ? 2 : model.Retry ? 1 : 0)) throw new InvalidDataException("Unexpected edit recovery.");
            var cycle = await service.AdvanceAsync();
            if (cycle.Stage != (i == 9 ? "RolledBack" : "Monitoring")) throw new InvalidOperationException(cycle.Stage);
        }
        var old = await store.BindSessionAsync("pinned", name);
        var fresh = await store.BindSessionAsync("fresh", name);
        if (fresh.Binding.ActivationRevision != 3 || fresh.Binding.Version != promoted.PreviousVersion || old.Binding != pinned.Binding)
            throw new InvalidOperationException("Rollback binding mismatch.");
        Console.WriteLine("PASS simulated health regression on restored revision 2, rollback revision 3, new and pinned sessions verified.");
    }

    private sealed class Deny : IToolApprover
    {
        public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest request, CancellationToken ct = default)
            => throw new InvalidOperationException();
    }

    private sealed class FaultModel : IChatClient
    {
        internal bool Fault, Retry;
        internal int Step;
        internal HarnessEditCase? Edit;
        internal Dictionary<string, string>? Modules;
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Unexpected model generation in rollback drill.");
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            if (Edit != null || Modules != null)
            {
                var n = Step++;
                var done = n >= (Retry || Fault ? 3 : 2);
                if (done) yield return new(ChatRole.Assistant, "ack");
                else
                {
                    var args = new Dictionary<string, object?>();
                    if (Modules != null)
                    {
                        if (n > 0)
                            foreach (var entry in Modules)
                                args[entry.Key[..^3]] = Fault || Retry && n == 1 ? "invalid code" : entry.Value;
                        yield return new(ChatRole.Assistant, [new FunctionCallContent("call-" + n, n == 0 ? "inspect_project" : "submit_project", args)]);
                    }
                    else
                    {
                        if (n > 0) args["replacement"] = Fault || (Retry && n == 1) ? "wrong" : Edit!.ReviewLine!;
                        yield return new(ChatRole.Assistant, [new FunctionCallContent("call-" + n, n == 0 ? "inspect_line" : "stage_edit", args)]);
                    }
                }
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(new() { TotalTokenCount = 55 })])
                { FinishReason = done ? ChatFinishReason.Stop : ChatFinishReason.ToolCalls };
                yield break;
            }
            var lines = messages.Last().Text.Split('\n').Skip(1).ToArray();
            var json = JsonSerializer.Serialize(Fault ? lines.Take(1).ToArray() : lines);
            yield return new(ChatRole.Assistant, "```json\n" + json + "\n```");
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(new UsageDetails
                { InputTokenCount=40,OutputTokenCount=15,TotalTokenCount=55 })])
            { FinishReason = ChatFinishReason.Stop };
        }
    }
}
