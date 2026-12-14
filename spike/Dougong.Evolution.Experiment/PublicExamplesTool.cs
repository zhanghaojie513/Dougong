using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution.Experiment;

internal sealed class PublicExamplesTool(string workspace) : IAgentTool
{
    internal const string ToolId = "verify_examples";
    internal const string Instruction = "After editing Program.cs, call verify_examples before finishing. " +
        "It builds and runs only fixed PUBLIC development examples, not hidden acceptance tests. " +
        "If an example fails, inspect the input/expected result and repair the program, then rerun while budget remains. " +
        "A public pass applies only to that exact source; rerun after any subsequent edit. Do not claim hidden tests passed.";
    // No model-selected split, test name, file path, executable or command.
    internal static Probe[] Examples => Fixtures.Scenarios.Where(s => s.Split == "development").SelectMany(s => s.Probes).ToArray();
    internal int Calls { get; private set; }
    internal int SuccessfulRuns { get; private set; }
    internal string? LastVerifiedSourceHash { get; private set; }

    public ToolDescriptor Descriptor { get; } = new(ToolId, ToolId, "1",
        "Build the current Program.cs and run fixed public CSV examples; returns inputs, expected values and actual checks. " +
        "Use after editing and before finishing; fix failures and rerun. At most two calls. Does NOT run validation or holdout.",
        JsonSerializer.SerializeToElement(new { type = "object", properties = new { }, additionalProperties = false }));
    public ToolPermission DescribePermission(JsonElement arguments) => new(ToolAccess.Read | ToolAccess.Write | ToolAccess.Execute,
        true, [workspace, Path.Combine(Path.GetDirectoryName(workspace)!, "public-examples")],
        ["dotnet build CsvTask.csproj --no-restore", "dotnet CsvTask.dll (fixed public inputs)"], []);
    public ToolExecutionPlan DescribeExecution(JsonElement arguments) => new(ToolConcurrency.WorkspaceExclusive)
    {
        Timeout = TimeSpan.FromSeconds(120),
    };

    public async ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        if (invocation.Arguments.ValueKind != JsonValueKind.Object || invocation.Arguments.EnumerateObject().Any())
            return Result(new { error = "No parameters accepted. Only fixed public examples are available." });
        if (Calls >= 2) return Result(new { error = "public-example-budget-exceeded" });
        Calls++;
        LastVerifiedSourceHash = null;
        var path = Path.Combine(workspace, "Program.cs");
        var sourceHash = Program.Hash(await File.ReadAllTextAsync(path, cancellationToken));
        var build = await Execution.BuildAsync(workspace, cancellationToken);
        var executions = new List<object>();
        Check[] checks = build.ExitCode == 0
            ? await Execution.VerifyAsync(workspace, Examples, cancellationToken, "public-examples", (probe, process, actual) =>
                executions.Add(new
                {
                    probe.Name, exit_code = process.ExitCode, diagnostic = process.Output[..Math.Min(2000, process.Output.Length)],
                    actual_json = actual is null ? null : actual[..Math.Min(4096, actual.Length)],
                }))
            : [new("public-build", false, "build-failed")];
        var unchanged = sourceHash == Program.Hash(await File.ReadAllTextAsync(path, cancellationToken));
        var passed = unchanged && checks.All(c => c.Passed);
        if (passed) { LastVerifiedSourceHash = sourceHash; SuccessfulRuns++; }
        return Result(new
        {
            public_examples = true, passed, source_hash = sourceHash, source_unchanged = unchanged,
            build_exit = build.ExitCode, build_output = build.Output[..Math.Min(4000, build.Output.Length)],
            examples = Examples.Select(p => new
            {
                p.Name, input_csv = p.Csv,
                expected = p.Expected.Select(r => new { id = r.Id, description = r.Description, total = r.Total }),
            }),
            checks, executions,
            note = "Training feedback only. Does not execute or reveal validation/holdout. Final acceptance is host-owned.",
        });
    }

    private static AgentToolResult Result(object value) => new(JsonSerializer.SerializeToElement(value));
}
