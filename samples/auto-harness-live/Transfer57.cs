using System.Diagnostics;
using System.Text.Json;
using Dougong.Evolution;

internal sealed class Transfer57(string root, string dir, Transfer57.Batch batch, bool live, bool delta, bool plain) : IRepositoryInterventionSandbox
{
    public sealed record Observation(string Id, string Outcome, string Failure, bool Covered, bool Reactivated,
        string[] Methods, string[][] Edges);
    public sealed record Control(string Method, Observation[] First, Observation[] Second);
    public sealed record Batch(string Snapshot, Observation[] Original, Observation[] Restored, Control[] Controls);
    private readonly HashSet<string> seen = [];
    private Observation[][]? changed;
    private string[] edits = [];
    private int index;
    private int original;
    private RepositoryTestReplay Replay(Observation[] rows, string? change)
    {
        var events = rows.Select(r => new RepositoryEvent(r.Id, r.Outcome, r.Failure, r.Covered, false)
        { Reactivated = r.Reactivated }).ToArray();
        var calls = rows.Where(r => r.Outcome != "skipped").SelectMany(r =>
            r.Methods.Select(m => new RepositoryInvocation(r.Id, m, null))
                .Concat(r.Edges.Select(e => new RepositoryInvocation(r.Id, e[1], e[0])))).ToArray();
        return new(batch.Snapshot, batch.Snapshot, "graph", change ?? "", events) { Calls = calls, EditedMethods = change == null ? [] : edits };
    }

    public Task<RepositoryTestReplay?> SuppressAsync(HarnessEvaluationTask task, string method, CancellationToken ct)
    {
        var row = batch.Controls.SingleOrDefault(c => c.Method == method);
        return Task.FromResult<RepositoryTestReplay?>(row == null ? null :
            Replay(seen.Add(method) ? row.First : row.Second, "suppress:" + method) with { EditedMethods = [method] });
    }

    public Task<RepositoryTestReplay> ReplayAsync(HarnessEvaluationTask task, string? change, CancellationToken ct)
    {
        var rows = change == null ? changed?[2] ?? (++original <= 2 ? batch.Original : batch.Restored) : changed![index++];
        return Task.FromResult(Replay(rows, change));
    }

    private async Task<JsonElement> GenerateLiveAsync(CancellationToken ct)
    {
        var info = new ProcessStartInfo("python3.12") { RedirectStandardOutput = true };
        info.ArgumentList.Add(Path.Combine(root, "samples/auto-harness-live/transfer57", "lines.py"));
        info.ArgumentList.Add("--live");
        info.ArgumentList.Add("--sdk");
        info.ArgumentList.Add(batch.Snapshot);
        using var p = Process.Start(info)!;
        using var registration = ct.Register(() => { if (!p.HasExited) p.Kill(true); });
        string output = await p.StandardOutput.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        if (p.ExitCode != 0) throw new InvalidDataException("Generation bridge failed");
        return JsonSerializer.Deserialize<JsonElement>(output);
    }

    public async Task<RepositoryAttempt> GenerateAsync(HarnessEvaluationRequest request, CancellationToken ct)
    {
        var r = live ? await GenerateLiveAsync(ct) :
            JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(dir, "checked"))).GetProperty("sdk");
        var usage = new HarnessResourceUsage(r.GetProperty("input").GetInt64() + r.GetProperty("output").GetInt64(), null, "USD");
        if (r.GetProperty(delta ? "correctedFiles" : "files").GetInt32() == 0) return new(null, usage);
        edits = JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(Path.Combine(dir, "methods")))!;
        changed = JsonSerializer.Deserialize<Observation[][]>(File.ReadAllBytes(Path.Combine(dir, plain ? "plainpatch" : "patched")))!;
        return new(r.GetProperty("response").GetString(), usage) { EditedMethods = edits };
    }

    public static async Task Run(string root, bool live, bool delta, bool plain)
    {
        var jobs = JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllBytes(Path.Combine(root, "samples/auto-harness-live/transfer57/tasks.json")))!;
        var report = new List<object>();
        foreach (var job in jobs)
        {
            var id = job.GetProperty("base").GetString()!;
            var dir = Path.Combine(root, "artifacts/transfer57/work", id);
            var path = Path.Combine(dir, plain ? "plain" : "causal");
            if (!File.Exists(path)) { report.Add(new { id, Feedback = "missing-stable-replay" }); continue; }
            var batch = JsonSerializer.Deserialize<Batch>(File.ReadAllBytes(path))!;
            if (batch.Snapshot != id) throw new InvalidDataException("Wrong replay");
            var host = new Transfer57(root, dir, batch, live, delta, plain);
            var result = await new RepositoryEvidenceEvaluator(host).EvaluateAsync(
                new("audit", id, new(id, job.GetProperty("title").GetString()!), new("audit", id, 1), new("audit", [])), default);
            report.Add(new { id, result.Passed, result.Feedback, result.ExecutionEvidence, result.Metrics!.Usage.Tokens });
        }
        Console.WriteLine(JsonSerializer.Serialize(report));
    }
}
