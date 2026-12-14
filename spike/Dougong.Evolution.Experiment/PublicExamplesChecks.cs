using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution.Experiment;

internal static class PublicExamplesChecks
{
    internal static async Task<Check[]> RunAsync(string root, CancellationToken ct)
    {
        var checks = new List<Check>();
        var workspace = Path.Combine(root, "public-feedback", "workspace");
        await Execution.PrepareAsync(workspace, Fixtures.Correct, ct);
        var tool = new PublicExamplesTool(workspace);
        var dispatcher = new ToolDispatcher(new ExperimentApprover(), workspace: workspace);
        dispatcher.Register(tool);
        var forbidden = await dispatcher.DispatchAsync(new("selector", PublicExamplesTool.ToolId,
            JsonSerializer.SerializeToElement(new { split = "holdout" })), ct);
        checks.Add(new("public-examples-cannot-select-hidden-split", tool.Calls == 0 &&
            (forbidden.Outcome == ToolCallOutcome.RejectedInvalidArguments ||
             forbidden.Result?.Content.TryGetProperty("error", out _) == true), "no selector reaches validation/holdout"));
        var pass = await dispatcher.DispatchAsync(new("public-good", PublicExamplesTool.ToolId, JsonSerializer.SerializeToElement(new { })), ct);
        checks.Add(new("public-examples-run-good-program-via-dispatcher", Flag(pass, "passed") &&
            tool.LastVerifiedSourceHash == Program.Hash(Fixtures.Correct), "actual public outputs, not build-only evidence"));
        checks.Add(new("public-examples-expose-development-inputs-only", pass.Result is { } goodResult &&
            goodResult.Content.GetProperty("examples").GetArrayLength() == 3 &&
            !goodResult.Content.ToString().Contains("embedded-lf", StringComparison.Ordinal) &&
            !goodResult.Content.ToString().Contains("combined-no-final-newline", StringComparison.Ordinal), "fixed public training examples"));
        await File.WriteAllTextAsync(Path.Combine(workspace, "Program.cs"), Fixtures.Seed, ct);
        checks.Add(new("public-example-pass-does-not-cover-later-edit", tool.LastVerifiedSourceHash != Program.Hash(Fixtures.Seed), "pass binds exact source hash"));
        var fail = await dispatcher.DispatchAsync(new("public-bad", PublicExamplesTool.ToolId, JsonSerializer.SerializeToElement(new { })), ct);
        checks.Add(new("public-examples-reject-buildable-defective-program", !Flag(fail, "passed") &&
            tool.LastVerifiedSourceHash is null && tool.Calls == 2, "behavior failure clears verified-source state"));
        checks.Add(new("public-examples-return-actionable-failure-details", fail.Result is { } badResult &&
            badResult.Content.GetProperty("executions").EnumerateArray().Any(e => e.GetProperty("exit_code").GetInt32() != 0 &&
                e.GetProperty("diagnostic").GetString()!.Contains("FormatException", StringComparison.Ordinal)), "public failure diagnostics are returned to the model"));
        var limit = await dispatcher.DispatchAsync(new("public-limit", PublicExamplesTool.ToolId, JsonSerializer.SerializeToElement(new { })), ct);
        checks.Add(new("public-examples-enforce-two-run-budget", tool.Calls == 2 &&
            limit.Result?.Content.GetProperty("error").GetString() == "public-example-budget-exceeded", "no third execution"));
        return checks.ToArray();
    }

    private static bool Flag(ToolDispatchResult result, string name) => result.Result is { } value &&
        value.Content.TryGetProperty(name, out var flag) && flag.ValueKind == JsonValueKind.True;
}
