using System.Text.Json;
using Dougong.Evolution;

// Replay recorded executions without opening model credentials or final scores.
sealed class Transcript55(Transcript55.Batch batch) : IRepositorySandbox
{
    public sealed record Batch(string Arm, string Receipt, long Tokens, string? Change, RepositoryTestReplay[] Runs);
    private readonly Queue<RepositoryTestReplay> runs = new(batch.Runs);
    public Task<RepositoryAttempt> GenerateAsync(HarnessEvaluationRequest request, CancellationToken ct) =>
        Task.FromResult(new RepositoryAttempt(batch.Change, new(batch.Tokens, null, "USD")));

    public Task<RepositoryTestReplay> ReplayAsync(HarnessEvaluationTask task, string? change, CancellationToken ct) =>
        Task.FromResult(runs.Dequeue());

    public static async Task Audit(string root)
    {
        var path = Path.Combine(root, "artifacts/transfer55/parent/transcripts.json");
        var batches = JsonSerializer.Deserialize<Batch[]>(File.ReadAllText(path))!;
        var rows = new List<object>();
        foreach (var b in batches)
        {
            var host = new Transcript55(b);
            var evaluator = new RepositoryEvidenceEvaluator(host);
            var result = await evaluator.EvaluateAsync(new("audit", b.Receipt, new(b.Arm, "round trip"),
                new("offline", b.Receipt, 1), new("offline", [])), default);
            if (host.runs.Count != 0) throw new InvalidDataException("Unused replays");
            rows.Add(new { b.Arm, b.Receipt, result.Passed, result.Feedback, result.ExecutionEvidence });
        }
        Console.WriteLine(JsonSerializer.Serialize(rows));
    }
}
