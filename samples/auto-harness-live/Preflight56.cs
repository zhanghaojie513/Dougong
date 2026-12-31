using System.Text.Json;
using Dougong.Evolution;

internal sealed class Preflight56(RepositoryTestReplay[] original) : IRepositorySandbox
{
    private int cursor;
    public Task<RepositoryTestReplay> ReplayAsync(HarnessEvaluationTask task, string? change, CancellationToken ct) =>
        Task.FromResult(original[cursor++]);

    public Task<RepositoryAttempt> GenerateAsync(HarnessEvaluationRequest request, CancellationToken ct) =>
        throw new InvalidOperationException("Unexpected generation in preflight.");

    public static async Task Run()
    {
        var batches = JsonSerializer.Deserialize<RepositoryTestReplay[][]>(await Console.In.ReadToEndAsync())!;
        var report = new List<object>();
        foreach (var batch in batches)
        {
            var host = new Preflight56(batch);
            var evaluator = new RepositoryEvidenceEvaluator(host);
            var id = batch[0].Snapshot;
            var result = await evaluator.EvaluateAsync(new("preflight", id, new(id, "review"),
                new("audit", id, 1), new("audit", [])), default);
            report.Add(new { id, claims = batch[0].Assertions.Length, result.Feedback, result.ExecutionEvidence,
                result.Metrics!.Usage.Tokens });
        }
        Console.WriteLine(JsonSerializer.Serialize(report));
    }
}
