using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution.Experiment;

internal sealed record ProcessResult(int ExitCode, string Output);

internal static class Execution
{
    internal static async Task<ProcessResult> ProcessAsync(string cwd, string[] args, int seconds, CancellationToken ct)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        // Do not pass model credentials to generated programs/build processes.
        foreach (var key in start.Environment.Keys.ToArray())
            if (key.Contains("KEY", StringComparison.OrdinalIgnoreCase) || key.Contains("TOKEN", StringComparison.OrdinalIgnoreCase)
                || key.Contains("SECRET", StringComparison.OrdinalIgnoreCase)) start.Environment.Remove(key);
        using var process = System.Diagnostics.Process.Start(start) ?? throw new IOException("Cannot start dotnet.");
        var stdout = ReadBoundedAsync(process.StandardOutput);
        var stderr = ReadBoundedAsync(process.StandardError);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            await Task.WhenAll(stdout, stderr);
            ct.ThrowIfCancellationRequested();
            return new(-1, "process-timeout");
        }
        return new(process.ExitCode, (await stdout) + (await stderr));
    }

    private static async Task<string> ReadBoundedAsync(StreamReader reader)
    {
        var result = new StringBuilder();
        var buffer = new char[2048];
        int count;
        while ((count = await reader.ReadAsync(buffer)) > 0)
            if (result.Length < 16000) result.Append(buffer, 0, Math.Min(count, 16000 - result.Length));
        return result.ToString();
    }

    internal static async Task PrepareAsync(string workspace, string source, CancellationToken ct)
    {
        Directory.CreateDirectory(workspace);
        await File.WriteAllTextAsync(Path.Combine(workspace, "CsvTask.csproj"), Fixtures.Project, ct);
        await File.WriteAllTextAsync(Path.Combine(workspace, "Program.cs"), source, ct);
        await File.WriteAllTextAsync(Path.Combine(workspace, "task.md"), Fixtures.Contract, ct);
        var restore = await ProcessAsync(workspace, ["restore", "CsvTask.csproj", "--ignore-failed-sources", "--nologo"], 60, ct);
        if (restore.ExitCode != 0) throw new IOException("Fixture restore failed: " + restore.Output);
    }

    internal static Task<ProcessResult> BuildAsync(string workspace, CancellationToken ct) =>
        ProcessAsync(workspace, ["build", "CsvTask.csproj", "--no-restore", "--nologo", "-v", "quiet"], 60, ct);

    internal static async Task<Check[]> VerifyAsync(string workspace, IEnumerable<Probe> probes, CancellationToken ct,
        string folder = "verification", Action<Probe, ProcessResult, string?>? observe = null)
    {
        // Separate host-owned input/output dirs. The coding agent has no tool for reading this location.
        var checks = new List<Check>();
        foreach (var probe in probes)
        {
            var dir = Path.Combine(Path.GetDirectoryName(workspace)!, folder, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var input = Path.Combine(dir, "input.csv");
            var output = Path.Combine(dir, "output.json");
            await File.WriteAllTextAsync(input, probe.Csv, new UTF8Encoding(false), ct);
            var run = await ProcessAsync(workspace,
                [Path.Combine(workspace, "bin", "Debug", "net11.0", "CsvTask.dll"), input, output], 10, ct);
            await File.WriteAllTextAsync(Path.Combine(dir, "process.txt"), run.Output, ct);
            var actual = File.Exists(output) ? await File.ReadAllTextAsync(output, ct) : null;
            observe?.Invoke(probe, run, actual);
            checks.Add(run.ExitCode == 0
                ? Fixtures.Judge(probe.Name, actual, probe.Expected)
                : new(probe.Name, false, $"program-exit-{run.ExitCode}"));
        }
        return checks.ToArray();
    }
}

internal sealed class ExperimentTool(string id, string workspace) : IAgentTool
{
    private int _builds;
    public ToolDescriptor Descriptor { get; } = new(id, id, "1", id switch
    {
        "read_file" => "Read Program.cs, task.md or CsvTask.csproj. No other paths are available.",
        "write_program" => "Replace Program.cs with complete C# source; cannot modify other files.",
        _ => "Build the current program with dotnet. At most two agent-requested builds per trial. Does not run behavioral tests.",
    }, JsonSerializer.SerializeToElement(id switch
    {
        "read_file" => new { type = "object", properties = new Dictionary<string, object> { ["path"] = new { type = "string" } }, required = new[] { "path" }, additionalProperties = false },
        "write_program" => new { type = "object", properties = new Dictionary<string, object> { ["content"] = new { type = "string" } }, required = new[] { "content" }, additionalProperties = false },
        _ => new { type = "object", properties = new Dictionary<string, object>(), required = Array.Empty<string>(), additionalProperties = false },
    }));

    public ToolPermission DescribePermission(JsonElement arguments) => new(
        id == "read_file" ? ToolAccess.Read : id == "build" ? ToolAccess.Execute : ToolAccess.Write,
        true, [workspace], id == "build" ? ["dotnet build CsvTask.csproj --no-restore"] : [], []);

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) => ToolExecutionPlan.Serial with
    {
        Timeout = TimeSpan.FromSeconds(75),
    };

    public async ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        object result;
        if (id == "read_file")
        {
            var name = invocation.Arguments.GetProperty("path").GetString();
            if (name is not ("Program.cs" or "task.md" or "CsvTask.csproj"))
                result = new { error = "Only Program.cs, task.md and CsvTask.csproj are readable." };
            else result = new { content = await File.ReadAllTextAsync(Path.Combine(workspace, name), cancellationToken) };
        }
        else if (id == "write_program")
        {
            var content = invocation.Arguments.GetProperty("content").GetString() ?? "";
            if (content.Length > 64000) result = new { error = "source-too-large" };
            else
            {
                await File.WriteAllTextAsync(Path.Combine(workspace, "Program.cs"), content, cancellationToken);
                result = new { written = "Program.cs", characters = content.Length };
            }
        }
        else if (++_builds > 2) result = new { error = "build-budget-exceeded" };
        else result = await Execution.BuildAsync(workspace, cancellationToken);
        return new(JsonSerializer.SerializeToElement(result));
    }
}

internal sealed class ExperimentApprover : IToolApprover
{
    public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest request, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(ToolApprovalDecision.Allow("Experiment-only tools in a fresh fixture workspace."));
}
