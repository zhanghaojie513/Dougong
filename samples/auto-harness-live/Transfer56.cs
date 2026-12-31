using System.Text.Json;
using Dougong.Evolution;

internal static class Transfer56
{
    public static async Task Run(string directory)
    {
        var data = JsonSerializer.Deserialize<JsonElement>(await Console.In.ReadToEndAsync());
        var memory = new HarnessLearningRuntime(directory);
        var family = data.GetProperty("family").GetString()!;
        if (!data.TryGetProperty("runs",out var input))
        {
            string mode;
            try { mode = await memory.SelectExperimentAsync(family, ["direct","brief"]); }
            catch (InvalidOperationException) { mode = "baseline"; }
            var judgments = RepositoryConstraints.Assess(data.GetProperty("target").GetString()!,
                data.GetProperty("first").Deserialize<RepositoryAssertion[]>()!,
                data.GetProperty("second").Deserialize<RepositoryAssertion[]>()!);
            Console.WriteLine(JsonSerializer.Serialize(new { mode, supported = judgments.Count(j => j.Expectation == HarnessOldExpectation.Supported),
                disputed = judgments.Count(j => j.Expectation == HarnessOldExpectation.Disputed), unknown = judgments.Count(j => j.Expectation == HarnessOldExpectation.Unknown) }));
            return;
        }
        var runs = input.Deserialize<RepositoryTestObservation[][]>()!;
        var state = runs.Length == 0 ? HarnessEvidenceState.Unknown :
            RepositoryBehavior.Compare(runs).Preserved ? HarnessEvidenceState.Preserved : HarnessEvidenceState.Regressed;
        await memory.RecordAsync(new(data.GetProperty("id").GetString()!,family,
            data.GetProperty("mode").GetString()!,state,null,data.GetProperty("tokens").GetInt64(),0,
            data.GetProperty("units").GetInt64()));
        Console.WriteLine(JsonSerializer.Serialize(new { state = state.ToString() }));
    }
}
