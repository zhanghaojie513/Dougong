using System.Text.Json;
using Dougong.Evolution;
var bundle = new HarnessBundle("probe", []);
var failed = new List<string>();
foreach (var payload in new[]
{
    "{\"trace\":{\"calls\":\"invalid\"}}",
    "{\"Trace\":{\"requests\":\"invalid\",\"calls\":[]}}",
    "{\"trace\":{\"calls\":[7]}}",
    "{\"trace\":{\"calls\":[null,{\"toolId\":\"read\",\"outcome\":1}]}}"
})
{
    try
    {
        var row = new HarnessDevelopmentObservation("task", "query", "failed",
            [new("contract", false, "host")], "host", false, null)
            { ExecutionEvidence = JsonSerializer.Deserialize<JsonElement>(payload) };
        var signals = HarnessTraceDiagnosis.Analyze(new(bundle, [row]));
        if (signals.Count != 1 || signals[0].Signal != "failed-contract") failed.Add(payload);
    }
    catch (Exception e) { failed.Add(payload + " " + e.GetType().Name); }
}
foreach (var error in failed) Console.WriteLine(error);
Console.WriteLine($"Trace robustness: {4 - failed.Count}/4");
return failed.Count == 0 ? 0 : 1;
